// Archives: unpack (to a folder, the "Extract" preset), convert between archive formats (ZIP, 7Z, TAR, TAR.GZ,
// TAR.BZ2, TAR.XZ, single-file GZ / BZ2 / XZ, the Minecraft and Modrinth packs that are ZIPs, see GamePacks, and Garry's
// Mod addons, see Gma), and "Compress into one archive" for any files (IFileCombiner).
// Reading uses the bundled 7-Zip (engines/7zip, LGPL, separate process) plus Filee's own ALZ, EGG and lzip readers;
// ZIP, TAR and TAR.GZ are written in-process, the other formats by 7-Zip. See docs/ENGINES.md.

using Filee.Core.Conversion;
using Filee.Core.Formats;
using Filee.Core.Platform;
using Filee.Core.Presets;
using Filee.Engines.Infrastructure;
using Microsoft.Extensions.Logging;

namespace Filee.Engines.Archives;

/// <summary>The archive engine.</summary>
public sealed class ArchiveConverter(ILogger<ArchiveConverter>? logger = null) : IConverter, IFileCombiner
{
    /// <summary>Archive formats Filee writes (plus <see cref="FormatRegistry.Folder"/>).</summary>
    private static readonly string[] ArchiveTargets = ["zip", "7z", "tar", "tgz", "tbz2", "txz", "gma", .. GamePacks.Formats];

    /// <summary>Compressed single files (no names or folders inside); they convert among each other.</summary>
    private static readonly string[] SingleFileSources = ["gz", "bz2", "xz", "lzma", "z", "lz", "zst"];

    private SevenZip? _sevenZip;

    public string Id => "archive";
    public string DisplayName => "Archives (7-Zip)";

    /// <summary>7-Zip already uses several threads; two jobs at once keep the disk busy without thrashing it.</summary>
    public int MaxParallelism => 2;

    public IReadOnlyList<ConversionEdge> Edges { get; } =
    [
        .. from source in ArchiveExtractor.ReadableFormats
           from target in ArchiveTargets.Append(FormatRegistry.Folder)
           select new ConversionEdge(source, target),
        .. from source in SingleFileSources
           from target in ArchivePacker.SingleFileFormats
           select new ConversionEdge(source, target),
        .. ArchiveExtractor.ReadableFormats.Select(source => new ConversionEdge(source, "iso", DirectOnly: true)),
        new ConversionEdge("cue", "iso"),
        .. new[] { "zip", "7z", "tar", "tgz", "tbz2", "txz", "gma" }
            .Select(target => new ConversionEdge(FormatRegistry.Folder, target, DirectOnly: true)),
    ];

    public EngineStatus GetStatus()
    {
        _sevenZip = SevenZip.Locate();
        return _sevenZip is null ? EngineStatus.Unavailable("engine.reason.not_installed") : EngineStatus.Available(_sevenZip.Executable, $"7-Zip {EngineVersions.Component("7zip")}");
    }

    public async Task<IReadOnlyList<string>> ConvertAsync(ConversionStep step, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        if (step.From == FormatRegistry.Folder)
        {
            var folder = new DirectoryInfo(Path.GetFullPath(Path.TrimEndingDirectorySeparator(step.InputPath)));
            if (!folder.Exists) throw new DirectoryNotFoundException(folder.FullName);
            if (folder.Parent is null || folder.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new ConversionRefusedException("error.unsupported_source", folder.FullName);
            var output = step.Output.Allocate(FormatRegistry.Get(step.To).PrimaryExtension);
            if (output is null) return [];
            var mark = MarkOfTheWeb.ReadFirst([folder.FullName], cancellationToken: cancellationToken);
            await CombineAsync([folder.FullName], output, step.To, step.Preset, step.WorkDirectory, progress, cancellationToken);
            if (mark is not null) MarkOfTheWeb.TryWrite(output, mark);
            return [output];
        }
        if (step.From == "cue" && step.To == "iso")
            return await Task.Run(() => CueSheet.ConvertToIso(step, progress, cancellationToken), cancellationToken);
        var sevenZip = _sevenZip ??= SevenZip.Locate();
        var extractor = new ArchiveExtractor(sevenZip, logger: logger, password: step.ArchivePassword?.Value);
        if (step.To == FormatRegistry.Folder)
            return await ExtractToFolderAsync(step, extractor, progress, cancellationToken);

        // Archive → archive: unpack into the job's work folder, then pack everything that came out.
        var scratch = Path.Combine(step.WorkDirectory, "archive-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(scratch);
        try
        {
            string unpacked;
            using (ProgressEstimate.Start(progress, TypicalDuration(step.InputPath), 0.02, 0.45))
                unpacked = await extractor.ExtractAsync(step.InputPath, step.From, scratch, cancellationToken);
            if (step.To == "iso")
            {
                cancellationToken.ThrowIfCancellationRequested();
                return await new FolderIsoConverter().ConvertAsync(
                    step with { InputPath = unpacked, From = FormatRegistry.Folder, OriginalSourcePath = step.OriginalSourcePath ?? step.InputPath },
                    Scaled(progress, 0.5, 1), cancellationToken);
            }
            if (GamePacks.Formats.Contains(step.To))
                unpacked = GamePacks.Root(unpacked, step.To);
            else if (step.To == "gma")
                unpacked = Gma.Root(unpacked);
            var items = Directory.EnumerateFileSystemEntries(unpacked)
                .Where(path => !ArchiveFiles.IsFinderFile(path))
                .Order(StringComparer.Ordinal)
                .Select(path => new PackItem(path, Path.GetFileName(path)))
                .ToList();

            var output = step.Output.Allocate(FormatRegistry.Get(step.To).PrimaryExtension);
            if (output is null)
                return [];
            await new ArchivePacker(sevenZip).PackAsync(items, output, step.To, step.Preset.Archive.Level, scratch,
                Scaled(progress, 0.5, 1), cancellationToken);
            progress?.Report(1);
            return [output];
        }
        finally
        {
            ArchiveFiles.TryDeleteFolder(scratch);
        }
    }

    /// <summary>
    /// Unpacks into the folder the output rule names. The archive is unpacked into a hidden folder next to it (same
    /// drive, so the final move is instant) and only moved into place when complete; one top folder is not nested twice.
    /// </summary>
    private static async Task<IReadOnlyList<string>> ExtractToFolderAsync(ConversionStep step, ArchiveExtractor extractor,
        IProgress<double>? progress, CancellationToken cancellationToken)
    {
        var output = step.Output.Allocate("");
        if (output is null)
            return [];

        var staging = Path.Combine(Path.GetDirectoryName(output)!, $".{Path.GetFileName(output)}.filee-{Guid.NewGuid().ToString("N")[..8]}");
        Directory.CreateDirectory(staging).Attributes |= FileAttributes.Hidden;
        try
        {
            string unpacked;
            using (ProgressEstimate.Start(progress, TypicalDuration(step.InputPath), 0.02, 0.95))
                unpacked = await extractor.ExtractAsync(step.InputPath, step.From, staging, cancellationToken);
            ArchiveFiles.MoveFolder(ArchiveFiles.ContentRoot(unpacked), output);
            progress?.Report(1);
            return [output];
        }
        finally
        {
            ArchiveFiles.TryDeleteFolder(staging);
        }
    }

    public bool CanCombineInto(string format) =>
        ArchivePacker.BuiltInFormats.Contains(format)
        || (ArchiveTargets.Contains(format) || ArchivePacker.SingleFileFormats.Contains(format))
           && (_sevenZip ??= SevenZip.Locate()) is not null;

    public async Task CombineAsync(IReadOnlyList<string> inputPaths, string outputPath, string format, Preset preset,
        string workDirectory, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        var sevenZip = ArchivePacker.BuiltInFormats.Contains(format) ? null : _sevenZip ??= SevenZip.Locate();
        // A pack (or a Garry's Mod addon) made from its folder holds the folder's content, so its marker file (addon.json)
        // is at the top.
        var entries = (GamePacks.Formats.Contains(format) || format == "gma") && inputPaths is [var folder] && Directory.Exists(folder)
            ? Directory.EnumerateFileSystemEntries(format == "gma" ? Gma.Root(folder) : GamePacks.Root(folder, format))
                .Where(path => !ArchiveFiles.IsFinderFile(path))
                .Order(StringComparer.Ordinal).Select(path => new PackItem(path, Path.GetFileName(path))).ToList()
            : UniqueEntries(inputPaths);
        await new ArchivePacker(sevenZip).PackAsync(entries, outputPath, format, preset.Archive.Level,
            workDirectory, progress, cancellationToken);
        progress?.Report(1);
    }

    /// <summary>
    /// Each file (or folder) under its own name; later ones with a name already used become "name (2).ext".
    /// </summary>
    internal static List<PackItem> UniqueEntries(IReadOnlyList<string> paths)
    {
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var items = new List<PackItem>();
        foreach (var path in paths)
        {
            var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
            var stem = Path.GetFileNameWithoutExtension(name);
            var ext = Path.GetExtension(name);
            for (var n = 2; !used.Add(name); n++)
                name = $"{stem} ({n}){ext}";
            items.Add(new PackItem(path, name));
        }
        return items;
    }

    /// <summary>Expected duration of unpacking for the progress estimate (~60 MB/s).</summary>
    private static TimeSpan TypicalDuration(string path) =>
        TimeSpan.FromSeconds(Math.Max(0.5, new FileInfo(path).Length / 60e6));

    private static IProgress<double>? Scaled(IProgress<double>? progress, double from, double to) =>
        progress is null ? null : new Progress<double>(p => progress.Report(from + (to - from) * p));
}
