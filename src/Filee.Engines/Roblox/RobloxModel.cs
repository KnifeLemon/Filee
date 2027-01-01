// The parsed tree of a Roblox place or model, the safety limits every reader honours, and the script files extracted
// from it with safe, unique names that follow the instance hierarchy.

using System.Text;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Core.Web;

namespace Filee.Engines.Roblox;

/// <summary>Safety caps for reading Roblox binary and XML files and writing their scripts.</summary>
internal sealed record RobloxLimits
{
    public static RobloxLimits Default { get; } = new();

    public long MaxFileSizeBytes { get; init; } = 2L * 1024 * 1024 * 1024;
    public int MaxChunkBytes { get; init; } = 256 * 1024 * 1024;
    public long MaxTotalDecompressedBytes { get; init; } = 1024L * 1024 * 1024;
    public int MaxClasses { get; init; } = 100_000;
    public int MaxInstances { get; init; } = 2_000_000;
    public int MaxScripts { get; init; } = 100_000;
    public int MaxScriptBytes { get; init; } = 64 * 1024 * 1024;
    public long MaxTotalSourceBytes { get; init; } = 512L * 1024 * 1024;
    public int MaxNameChars { get; init; } = 4096;
    public int MaxTreeDepth { get; init; } = 64;
}

/// <summary>One Roblox instance node: its class, Name property, optional script Source and parent index.</summary>
internal sealed class RobloxInstance
{
    public required string ClassName { get; init; }
    public string? Name { get; set; }
    public string? Source { get; set; }
    public int Parent { get; set; } = -2;
}

/// <summary>Instances in file order and the ordered child lists of the tree (-1 holds the roots).</summary>
internal sealed class RobloxDocument
{
    public List<RobloxInstance> Instances { get; } = [];
    public Dictionary<int, List<int>> ChildrenByParent { get; } = [];

    public void AddChild(int parent, int child)
    {
        if (!ChildrenByParent.TryGetValue(parent, out var list))
            ChildrenByParent[parent] = list = [];
        list.Add(child);
    }

    /// <summary>Rejects missing parents, cycles, duplicate children, orphan nodes and trees deeper than the cap.</summary>
    public void Validate(RobloxLimits limits, CancellationToken cancellationToken)
    {
        var count = Instances.Count;
        for (var i = 0; i < count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var parent = Instances[i].Parent;
            if (parent < -1 || parent >= count || parent == i)
                throw RobloxErrors.Invalid("tree parent");
        }

        var visited = new bool[count];
        var visitedCount = 0;
        var stack = new Stack<(int Index, int Depth)>();
        if (ChildrenByParent.TryGetValue(-1, out var roots))
            for (var i = roots.Count - 1; i >= 0; i--)
                stack.Push((roots[i], 1));
        while (stack.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (index, depth) = stack.Pop();
            if (index < 0 || index >= count || visited[index])
                throw RobloxErrors.Invalid("tree cycle");
            visited[index] = true;
            visitedCount++;
            if (depth > limits.MaxTreeDepth)
                throw RobloxErrors.TooLarge($"tree depth > {limits.MaxTreeDepth}");
            if (ChildrenByParent.TryGetValue(index, out var children))
                for (var i = children.Count - 1; i >= 0; i--)
                    stack.Push((children[i], depth + 1));
        }
        if (visitedCount != count)
            throw RobloxErrors.Invalid("tree disconnected");
    }
}

/// <summary>A script file planned for extraction, relative path using '/' and its exact source text.</summary>
internal sealed record RobloxScriptFile(string RelativePath, string Source);

/// <summary>Format helpers, script path planning and staged writing shared by the binary and XML readers.</summary>
internal static class RobloxScripts
{
    public static bool IsScript(string className) => className is "Script" or "LocalScript" or "ModuleScript";

    public static string Suffix(string className) => className switch
    {
        "Script" => ".server.luau",
        "LocalScript" => ".client.luau",
        _ => ".luau",
    };

    /// <summary>Builds the relative .luau paths of every script, deduplicating sibling names case-insensitively.</summary>
    public static List<RobloxScriptFile> Plan(RobloxDocument document, RobloxLimits limits, CancellationToken cancellationToken)
    {
        var count = document.Instances.Count;
        if (count == 0)
            throw RobloxErrors.NoScripts();

        var hasScript = new bool[count];
        var roots = document.ChildrenByParent.GetValueOrDefault(-1) ?? [];
        foreach (var root in roots)
            MarkScripts(root, document, hasScript, cancellationToken);

        var files = new List<RobloxScriptFile>();
        var baseUsed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var baseSegments = new List<string>();
        foreach (var root in roots)
            if (hasScript[root])
                Walk(root, document, hasScript, baseSegments, baseUsed, files, limits, cancellationToken);
        if (files.Count == 0)
            throw RobloxErrors.NoScripts();
        return files;
    }

    private static bool MarkScripts(int index, RobloxDocument document, bool[] hasScript, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var node = document.Instances[index];
        var found = IsScript(node.ClassName) && node.Source is not null;
        if (document.ChildrenByParent.TryGetValue(index, out var children))
            foreach (var child in children)
                found |= MarkScripts(child, document, hasScript, cancellationToken);
        hasScript[index] = found;
        return found;
    }

    private static void Walk(int index, RobloxDocument document, bool[] hasScript, List<string> segments,
        HashSet<string> used, List<RobloxScriptFile> files, RobloxLimits limits, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var node = document.Instances[index];
        var children = document.ChildrenByParent.GetValueOrDefault(index);
        if (IsScript(node.ClassName) && node.Source is not null)
        {
            if (files.Count >= limits.MaxScripts)
                throw RobloxErrors.TooLarge($"scripts > {limits.MaxScripts}");
            var baseName = SafeName(node.Name, node.ClassName, limits.MaxNameChars);
            var fileName = UniqueFile(baseName, Suffix(node.ClassName), used);
            var source = node.Source ?? "";
            var bytes = Encoding.UTF8.GetByteCount(source);
            if (bytes > limits.MaxScriptBytes)
                throw RobloxErrors.TooLarge($"script > {limits.MaxScriptBytes / (1024 * 1024)} MB");
            segments.Add(fileName);
            files.Add(new RobloxScriptFile(string.Join('/', segments), source));
            segments.RemoveAt(segments.Count - 1);

            // Rarely a Script holds child scripts: keep them in a folder beside its own file.
            if (children is { Count: > 0 } && children.Any(child => hasScript[child]))
            {
                var folder = UniqueFolder(SafeName(node.Name, node.ClassName, limits.MaxNameChars), used);
                segments.Add(folder);
                var childUsed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var child in children)
                    if (hasScript[child])
                        Walk(child, document, hasScript, segments, childUsed, files, limits, cancellationToken);
                segments.RemoveAt(segments.Count - 1);
            }
            return;
        }

        var nodeFolder = UniqueFolder(SafeName(node.Name, node.ClassName, limits.MaxNameChars), used);
        segments.Add(nodeFolder);
        var nestedUsed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (children is not null)
            foreach (var child in children)
                if (hasScript[child])
                    Walk(child, document, hasScript, segments, nestedUsed, files, limits, cancellationToken);
        segments.RemoveAt(segments.Count - 1);
    }

    private static string SafeName(string? raw, string fallback, int maxChars)
    {
        var name = string.IsNullOrWhiteSpace(raw) ? fallback : raw;
        name = name.Replace('/', '_').Replace('\\', '_');
        var safe = WebFileNames.Sanitize(name, fallback);
        if (safe.Length > maxChars)
            safe = safe[..maxChars].TrimEnd(' ', '.');
        if (safe.Length == 0)
            safe = fallback;
        return safe;
    }

    private static string UniqueFile(string baseName, string suffix, HashSet<string> used)
    {
        var stem = OutputPathResolver.Shortened(baseName, 90).TrimEnd(' ', '.');
        if (stem.Length == 0)
            stem = "script";
        for (var n = 1; ; n++)
        {
            var raw = n == 1 ? stem + suffix : $"{stem} ({n}){suffix}";
            var candidate = WebFileNames.Sanitize(raw, "script" + suffix);
            if (used.Add(candidate))
                return candidate;
        }
    }

    private static string UniqueFolder(string baseName, HashSet<string> used)
    {
        for (var n = 1; ; n++)
        {
            var raw = n == 1 ? baseName : $"{baseName} ({n})";
            var candidate = WebFileNames.Sanitize(raw, "folder");
            if (used.Add(candidate))
                return candidate;
        }
    }

    /// <summary>Writes every planned script below <paramref name="folder"/>, creating its folders.</summary>
    public static void WriteToFolder(IReadOnlyList<RobloxScriptFile> files, string folder, CancellationToken cancellationToken,
        Action<double>? progress = null)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        Directory.CreateDirectory(root);
        for (var i = 0; i < files.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var file = files[i];
            var path = Path.GetFullPath(Path.Combine(root, file.RelativePath.Replace('/', Path.DirectorySeparatorChar)));
            if (!path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw RobloxErrors.Invalid("unsafe path");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, file.Source, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            progress?.Invoke((i + 1) / (double)files.Count);
        }
    }
}

/// <summary>Refusals shared by the Roblox readers and exporter.</summary>
internal static class RobloxErrors
{
    public static ConversionRefusedException Invalid(string detail) => new("error.rbxl_invalid", detail);

    public static ConversionRefusedException TooLarge(string detail) => new("error.document_too_large", detail);

    public static ConversionRefusedException NoScripts() => new("error.rbxl_no_scripts");
}
