// Turns an OutputRule + source file into the concrete output path. Pure logic, unit tested.

using System.Text;
using System.Text.RegularExpressions;
using Filee.Core.Formats;

namespace Filee.Core.Presets;

/// <summary>Resolves output file paths from <see cref="OutputRule"/>s.</summary>
public static partial class OutputPathResolver
{
    /// <summary>Values available to file name pattern tokens.</summary>
    /// <param name="Name">What <c>{name}</c> stands for instead of the source's own name (<see cref="OutputRule.SourceNames"/>).</param>
    public readonly record struct Tokens(string SourcePath, string PresetName, int Index, DateTime Now, bool SourceIsFolder = false,
        string? Name = null)
    {
        /// <summary>The source's name as <c>{name}</c> gives it: a folder's whole name, a file's without its extension.</summary>
        public string SourceName => Name ?? (SourceIsFolder
            ? Path.GetFileName(Path.TrimEndingDirectorySeparator(SourcePath))
            : FormatRegistry.NameWithoutExtension(SourcePath));
    }

    /// <summary><paramref name="tokens"/> with the name <paramref name="rule"/> gives their source, if it gives one.</summary>
    public static Tokens Named(OutputRule rule, Tokens tokens) =>
        tokens.Name is null && rule.SourceNames?.GetValueOrDefault(Path.TrimEndingDirectorySeparator(Path.GetFullPath(tokens.SourcePath))) is { } name
            ? tokens with { Name = name }
            : tokens;

    /// <summary>
    /// Computes the output path for one output file.
    /// </summary>
    /// <param name="rule">Placement rule of the preset.</param>
    /// <param name="tokens">Token values for the file name pattern.</param>
    /// <param name="targetExtension">Extension of the output, without dot; empty for a folder (archive extraction).</param>
    /// <param name="exists">Returns true if a path is already taken (on disk or reserved by this batch).</param>
    /// <param name="suffix">Optional suffix appended to the name, e.g. <c>"_p3"</c> for page 3.</param>
    /// <param name="protectedPaths">Batch inputs and completed outputs that must never be overwritten.</param>
    /// <returns>The path to write, or <c>null</c> when the rule says to skip an existing file.</returns>
    public static string? Resolve(OutputRule rule, Tokens tokens, string targetExtension,
        Func<string, bool> exists, string? suffix = null, IEnumerable<string>? protectedPaths = null)
    {
        // A folder given as "Photos\" (the command line keeps what was typed) is named and placed like "Photos".
        tokens = Named(rule, tokens with { SourcePath = Path.TrimEndingDirectorySeparator(tokens.SourcePath) });
        var sourceDir = rule.SourceFolders?.GetValueOrDefault(Path.GetFullPath(tokens.SourcePath)) is { } shortcutFolder
            ? Path.GetFullPath(shortcutFolder)
            : string.IsNullOrWhiteSpace(rule.SourceFolder)
                ? Path.GetDirectoryName(Path.GetFullPath(tokens.SourcePath)) ?? ""
                : Path.GetFullPath(rule.SourceFolder);
        var dir = rule.Location switch
        {
            OutputLocation.Subfolder => Path.Combine(sourceDir, Sanitize(ExpandPattern(rule.SubfolderName, tokens), "converted")),
            OutputLocation.CustomFolder when !string.IsNullOrWhiteSpace(rule.CustomFolder) =>
                Path.Combine(rule.CustomFolder, SubfolderBelow(rule.KeepFoldersFrom, sourceDir)),
            _ => sourceDir,
        };

        var sourceName = tokens.SourceName;
        var ext = targetExtension.TrimStart('.');
        // Dots before the extension are part of the name ("test....wav", #2051); only a folder can't end in one.
        var name = Sanitize(Rename(ExpandPattern(rule.FileNamePattern, tokens), rule.Renames), sourceName, keepEndDots: ext.Length > 0) + suffix;
        string PathFor(string baseName) => Path.Combine(dir, ext.Length == 0 ? baseName : $"{baseName}.{ext}");
        var candidate = PathFor(name);

        // The files that belong to the source are safe too: "film.idx" as MicroDVD would replace its pictures, "film.sub".
        var companions = CompanionFiles.Of(tokens.SourcePath);
        // ponytail: A linear scan per candidate suits interactive batches. Index full paths once if large batches need it.
        bool IsProtected(string path) => PathsEqual(path, tokens.SourcePath) || companions.Any(own => PathsEqual(path, own))
            || protectedPaths?.Any(other => PathsEqual(path, other)) == true;

        var isProtected = IsProtected(candidate);
        if (!isProtected && !exists(candidate))
            return candidate;
        // The save dialog asked about replacing exactly this file ("Ask every time"); any other keeps the policy.
        if (!isProtected && rule.ConfirmedPath is { } confirmed && PathsEqual(candidate, confirmed))
            return candidate;

        if (!isProtected && rule.Conflict == ConflictPolicy.Overwrite)
            return candidate;
        if (!isProtected && rule.Conflict == ConflictPolicy.Skip)
            return null;

        for (var n = 2; ; n++)
        {
            candidate = PathFor($"{name} ({n})");
            if (!exists(candidate) && !IsProtected(candidate))
                return candidate;
        }
    }

    /// <summary>
    /// The path of <paramref name="folder"/> below <paramref name="root"/> (<c>2025\scans</c>), or empty when there is no
    /// root, or the folder is the root itself or lies outside it.
    /// </summary>
    private static string SubfolderBelow(string root, string folder)
    {
        if (string.IsNullOrWhiteSpace(root))
            return "";
        var relative = Path.GetRelativePath(Path.GetFullPath(root), folder);
        return relative == "." || Path.IsPathRooted(relative) || relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            ? ""
            : relative;
    }

    /// <summary>Applies <paramref name="steps"/> to <paramref name="name"/> in order.</summary>
    public static string Rename(string name, IEnumerable<RenameStep> steps) =>
        steps.Aggregate(name, (current, step) => step.Apply(current));

    /// <summary>
    /// Replaces the regular expression <paramref name="find"/> in <paramref name="name"/>. A pattern that isn't valid
    /// (see <see cref="RenameError"/>) or runs too long leaves the name as it is.
    /// </summary>
    public static string Rename(string name, string? find, string? replace)
    {
        if (string.IsNullOrEmpty(find))
            return name;
        try
        {
            return Regex.Replace(name, find, replace ?? "", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(250));
        }
        catch (Exception ex) when (ex is ArgumentException or RegexMatchTimeoutException)
        {
            return name;
        }
    }

    /// <summary>Why <paramref name="find"/> is not a valid regular expression, or null.</summary>
    public static string? RenameError(string? find)
    {
        if (string.IsNullOrEmpty(find))
            return null;
        try
        {
            _ = new Regex(find, RegexOptions.CultureInvariant);
            return null;
        }
        catch (ArgumentException ex)
        {
            return ex.Message;
        }
    }

    /// <summary>Replaces <c>{token}</c> placeholders in a file name pattern.</summary>
    public static string ExpandPattern(string pattern, Tokens tokens)
    {
        if (string.IsNullOrWhiteSpace(pattern))
            pattern = "{name}";

        // One pass over the pattern only: a source named "Minutes {date}.docx" keeps "{date}" in its name instead of
        // having the token inside the inserted name expanded too.
        return Token().Replace(pattern, match => match.Groups[1].Value.ToLowerInvariant() switch
        {
            "name" => tokens.SourceName,
            "ext" => tokens.SourceIsFolder ? "" : FormatRegistry.ExtensionOf(tokens.SourcePath),
            "preset" => tokens.PresetName,
            "date" => tokens.Now.ToString("yyyyMMdd"),
            "time" => tokens.Now.ToString("HHmmss"),
            _ => tokens.Index.ToString(),
        });
    }

    [GeneratedRegex(@"\{(name|ext|preset|date|time|index)\}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Token();

    /// <summary>
    /// <paramref name="name"/> as a pattern that writes it as it is: a pattern has no escape, so a token in it
    /// ("Minutes {date}") becomes "(date)" rather than today's date.
    /// </summary>
    public static string Literal(string name) => Token().Replace(name, "($1)");

    /// <summary>
    /// <paramref name="name"/> cut to whole characters within <paramref name="maxBytes"/> UTF-8 bytes, so a longer name
    /// built from it still fits the 255 bytes a file name may have.
    /// </summary>
    public static string Shortened(string name, int maxBytes)
    {
        if (Encoding.UTF8.GetByteCount(name) <= maxBytes)
            return name;
        var kept = new StringBuilder();
        var bytes = 0;
        var characters = System.Globalization.StringInfo.GetTextElementEnumerator(name);
        while (characters.MoveNext())
        {
            var character = characters.GetTextElement();
            bytes += Encoding.UTF8.GetByteCount(character);
            if (bytes > maxBytes)
                break;
            kept.Append(character);
        }
        return kept.ToString().TrimEnd();
    }

    /// <summary>
    /// A name without the number <see cref="Resolve"/> gives a name already taken ("photo (2)" → "photo").
    /// </summary>
    public static string WithoutCopyNumber(string name) => CopyNumber().Replace(name, "");

    [GeneratedRegex(@" \(\d+\)$", RegexOptions.CultureInvariant)]
    private static partial Regex CopyNumber();

    /// <summary>Removes characters that are invalid in file names on any supported OS.</summary>
    /// <param name="keepEndDots">Keeps dots at the end: the name gets an extension after them.</param>
    public static string Sanitize(string name, string fallback, bool keepEndDots = false)
    {
        var invalid = Path.GetInvalidFileNameChars().Concat(['<', '>', ':', '"', '/', '\\', '|', '?', '*']).ToHashSet();
        var sb = new StringBuilder(name.Length);
        foreach (var c in name)
            sb.Append(invalid.Contains(c) || char.IsControl(c) ? '_' : c);

        var result = sb.ToString().Trim();
        if (!keepEndDots)
            result = result.TrimEnd('.');
        return result.TrimEnd('.').Length == 0 ? fallback : result;
    }

    private static bool PathsEqual(string a, string b) =>
        // A Unix mount may still be case-insensitive. Prefer a numbered output to risking the source.
        string.Equals(Path.GetFullPath(a), Path.GetFullPath(b),
            StringComparison.OrdinalIgnoreCase);
}
