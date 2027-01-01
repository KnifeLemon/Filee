// Roblox places (.rbxl binary, .rbxlx XML) and models (.rbxm, .rbxmx) to a folder, ZIP, TAR or TAR.GZ of the
// Script, LocalScript and ModuleScript sources as .luau files, keeping the place's instance tree as folders (#2267).

using Filee.Core.Conversion;
using Filee.Core.Formats;
using Filee.Core.Platform;
using Filee.Engines.Archives;
using Filee.Engines.Infrastructure;

namespace Filee.Engines.Roblox;

/// <summary>Extracts the scripts of Roblox place and model files as .luau files.</summary>
public sealed class RobloxConverter : IConverter
{
    private static readonly string[] Sources = ["rbxl", "rbxlx", "rbxm", "rbxmx"];
    private static readonly string[] Targets = ["zip", "tar", "tgz", FormatRegistry.Folder];

    public string Id => "roblox";
    public string DisplayName => "Roblox places & models (built-in)";
    public int MaxParallelism => 0;

    public IReadOnlyList<ConversionEdge> Edges { get; } =
        [.. Sources.SelectMany(source => Targets.Select(target => new ConversionEdge(source, target)))];

    public EngineStatus GetStatus() =>
        EngineStatus.Available("RBXL, RBXLX, RBXM, RBXMX → folder / ZIP of .luau scripts", EngineVersions.BuiltIn);

    public async Task<IReadOnlyList<string>> ConvertAsync(ConversionStep step, IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        if (step.To == FormatRegistry.Folder)
            return await Task.Run(() => ConvertToFolder(step, progress, cancellationToken), cancellationToken);
        if (step.To is not ("zip" or "tar" or "tgz"))
            throw new NotSupportedException(step.To);
        return await ConvertToArchiveAsync(step, progress, cancellationToken);
    }

    private static IReadOnlyList<string> ConvertToFolder(ConversionStep step, IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        var output = step.Output.Allocate("");
        if (output is null)
            return [];
        progress?.Report(0.05);
        var scripts = ReadScripts(step.InputPath, limits: null, cancellationToken);
        progress?.Report(0.15);

        var fullOutput = Path.GetFullPath(output);
        var parent = Path.GetDirectoryName(fullOutput)!;
        Directory.CreateDirectory(parent);
        var staging = Path.Combine(parent, $".{Path.GetFileName(fullOutput)}.filee-{Guid.NewGuid().ToString("N")[..8]}");
        Directory.CreateDirectory(staging).Attributes |= FileAttributes.Hidden;
        try
        {
            RobloxScripts.WriteToFolder(scripts, staging, cancellationToken, done => progress?.Report(0.15 + 0.75 * done));
            MarkOfTheWeb.Copy(step.InputPath, Directory.EnumerateFiles(staging, "*",
                new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }));
            ArchiveFiles.MoveFolder(staging, output);
            progress?.Report(1);
            return [output];
        }
        finally
        {
            ArchiveFiles.TryDeleteFolder(staging);
        }
    }

    private static async Task<IReadOnlyList<string>> ConvertToArchiveAsync(ConversionStep step, IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        var output = step.Output.Allocate(step.To);
        if (output is null)
            return [];
        progress?.Report(0.05);
        var scripts = await Task.Run(() => ReadScripts(step.InputPath, limits: null, cancellationToken), cancellationToken);
        progress?.Report(0.15);

        var staging = Path.Combine(step.WorkDirectory, "roblox-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(staging);
        try
        {
            await Task.Run(
                () => RobloxScripts.WriteToFolder(scripts, staging, cancellationToken, done => progress?.Report(0.15 + 0.55 * done)),
                cancellationToken);
            var items = Directory.EnumerateFileSystemEntries(staging)
                .Where(path => !ArchiveFiles.IsFinderFile(path))
                .Order(StringComparer.Ordinal)
                .Select(path => new PackItem(path, Path.GetFileName(path)))
                .ToList();
            var scaled = progress is null ? null : new Progress<double>(done => progress.Report(0.7 + 0.3 * done));
            await new ArchivePacker(null).PackAsync(items, output, step.To, step.Preset.Archive.Level,
                step.WorkDirectory, scaled, cancellationToken);
            progress?.Report(1);
            return [output];
        }
        finally
        {
            ArchiveFiles.TryDeleteFolder(staging);
        }
    }

    /// <summary>Reads a place or model (binary or XML, whatever its extension says) and plans its .luau script files.</summary>
    internal static List<RobloxScriptFile> ReadScripts(string path, RobloxLimits? limits = null,
        CancellationToken cancellationToken = default)
    {
        limits ??= RobloxLimits.Default;
        var length = new FileInfo(path).Length;
        if (length > limits.MaxFileSizeBytes)
            throw RobloxErrors.TooLarge($"{length / (1024 * 1024)} MB");
        var head = new byte[Math.Min(512L, length)];
        using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan))
        {
            var read = stream.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
            if (read != head.Length)
                head = head[..read];
        }
        if (head.Length == 0)
            throw RobloxErrors.Invalid("empty");
        var document = RobloxBinary.LooksBinary(head)
            ? RobloxBinary.Read(path, limits, cancellationToken)
            : LooksLikeXml(head)
                ? RobloxXml.Read(path, limits, cancellationToken)
                : throw RobloxErrors.Invalid("format");
        return RobloxScripts.Plan(document, limits, cancellationToken);
    }

    private static bool LooksLikeXml(ReadOnlySpan<byte> head)
    {
        var index = head.Length >= 3 && head[0] == 0xEF && head[1] == 0xBB && head[2] == 0xBF ? 3 : 0;
        while (index < head.Length && head[index] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
            index++;
        return index < head.Length && head[index] == (byte)'<';
    }
}
