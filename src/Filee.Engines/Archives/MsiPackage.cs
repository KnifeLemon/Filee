// Extracts files from a Windows Installer (.msi) package with their real names and administrative-image folder layout
// by reading the MSI database tables and unpacking embedded or neighbouring CAB archives with 7-Zip. Nothing is run.

using Filee.Core.Conversion;
using Microsoft.Extensions.Logging;

namespace Filee.Engines.Archives;

/// <summary>Unpacks Windows Installer (.msi) packages without executing Windows Installer.</summary>
internal static class MsiPackage
{
    private sealed record PlannedFile(MsiFileRow Row, string RelativePath, string DestinationPath);

    /// <summary>
    /// Unpacks the files listed in <paramref name="msiPath"/> into <paramref name="targetDirectory"/> using their real
    /// names and folders.
    /// </summary>
    public static async Task ExtractAsync(
        string msiPath,
        string targetDirectory,
        SevenZip? sevenZip,
        string scratchRoot,
        Func<string, long>? streamLimit,
        ILogger? logger,
        CancellationToken cancellationToken)
    {
        var archiveName = Path.GetFileName(msiPath);
        var fullMsiPath = Path.GetFullPath(msiPath);
        var msiDirectory = Path.GetDirectoryName(fullMsiPath)!;

        using var compound = CompoundFile.Open(msiPath);
        var db = MsiDatabase.Read(compound, archiveName, cancellationToken);
        if (db.Files.Count == 0)
            throw new ConversionRefusedException("error.msi_no_files");

        var directories = new Dictionary<string, MsiDirectoryRow>(StringComparer.Ordinal);
        foreach (var dir in db.Directories)
            directories.TryAdd(dir.Directory, dir);
        var components = new Dictionary<string, MsiComponentRow>(StringComparer.Ordinal);
        foreach (var comp in db.Components)
            components.TryAdd(comp.Component, comp);

        // Validate every resolved output path before extracting anything so a malicious path cannot write outside.
        var planned = new List<PlannedFile>(db.Files.Count);
        foreach (var file in db.Files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var relative = ResolveRelativePath(file, components, directories);
            var destination = ArchiveSafety.ResolveEntryPath(targetDirectory, relative, archiveName);
            planned.Add(new PlannedFile(file, relative, destination));
        }

        // Index non-table root streams by their decoded MSI names for "#cabinet" lookups.
        var embeddedStreams = new Dictionary<string, CompoundStreamEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var stream in compound.Streams)
        {
            var decoded = MsiDatabase.DecodeStreamName(stream.Name, out var isTable);
            if (!isTable)
                embeddedStreams.TryAdd(decoded, stream);
        }

        var extracted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // Files whose medium names a cabinet: their bytes are only ever taken from that cabinet, never from a file
        // that happens to sit beside the .msi under the same name.
        var inCabinets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var mediaList = db.Media.OrderBy(m => m.LastSequence).ThenBy(m => m.DiskId).ToList();
        var previousLastSequence = int.MinValue;

        foreach (var media in mediaList)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var mediaFiles = planned
                .Where(f => f.Row.Sequence > previousLastSequence && f.Row.Sequence <= media.LastSequence && !extracted.Contains(f.Row.FileKey))
                .ToList();
            previousLastSequence = media.LastSequence;

            if (mediaFiles.Count == 0 || string.IsNullOrWhiteSpace(media.Cabinet))
                continue;
            inCabinets.UnionWith(mediaFiles.Select(f => f.Row.FileKey));

            var cabinet = media.Cabinet.Trim();
            if (cabinet.StartsWith('#'))
            {
                var streamName = cabinet[1..];
                if (!embeddedStreams.TryGetValue(streamName, out var cabStream))
                    continue;
                await ExtractEmbeddedCabAsync(
                    compound, cabStream, mediaFiles, extracted, archiveName,
                    RequireSevenZip(sevenZip), scratchRoot, streamLimit, cancellationToken);
            }
            else if (TryResolveExternalCab(msiDirectory, cabinet) is { } externalCab)
            {
                await ExtractCabFileAsync(
                    externalCab, mediaFiles, extracted, archiveName,
                    RequireSevenZip(sevenZip), scratchRoot, cancellationToken);
            }
        }

        // Uncompressed packages (media without a cabinet) store files directly beside the .msi at the
        // administrative-image path.
        var fullMsiDirectory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(msiDirectory));
        foreach (var item in planned)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (extracted.Contains(item.Row.FileKey) || inCabinets.Contains(item.Row.FileKey))
                continue;
            var sourcePath = ArchiveSafety.ResolveEntryPath(fullMsiDirectory, item.RelativePath, archiveName);
            if (!File.Exists(sourcePath)
                || string.Equals(sourcePath, fullMsiPath, StringComparison.OrdinalIgnoreCase)
                || File.GetAttributes(sourcePath).HasFlag(FileAttributes.ReparsePoint))
            {
                continue;
            }

            var length = new FileInfo(sourcePath).Length;
            ArchiveSafety.EnsureRoom(length, targetDirectory, archiveName);
            Directory.CreateDirectory(Path.GetDirectoryName(item.DestinationPath)!);
            var dest = ArchiveFiles.UniquePath(item.DestinationPath);
            using (var input = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16))
            using (var output = new FileStream(dest, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16))
                ArchiveFiles.CopyLimited(input, output, length, cancellationToken);
            extracted.Add(item.Row.FileKey);
        }

        if (extracted.Count == 0)
            throw new ConversionRefusedException("error.msi_no_files");

        var missing = planned.Count - extracted.Count;
        if (missing > 0)
            logger?.LogWarning("{File}: {Missing} of {Total} file(s) in the MSI package were missing and left out",
                archiveName, missing, planned.Count);
    }

    private static async Task ExtractEmbeddedCabAsync(
        CompoundFile compound,
        CompoundStreamEntry cabStream,
        List<PlannedFile> mediaFiles,
        HashSet<string> extracted,
        string archiveName,
        SevenZip sevenZip,
        string scratchRoot,
        Func<string, long>? streamLimit,
        CancellationToken cancellationToken)
    {
        var limit = (streamLimit ?? ArchiveSafety.StreamLimit)(scratchRoot);
        ArchiveSafety.EnsureRoom(cabStream.Size, scratchRoot, archiveName);
        var tempCab = Path.Combine(scratchRoot, $"msi-cab-{Guid.NewGuid():N}.cab");
        try
        {
            using (var output = new FileStream(tempCab, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16))
                compound.CopyTo(cabStream, output, limit, cancellationToken);
            await ExtractCabFileAsync(tempCab, mediaFiles, extracted, archiveName, sevenZip, scratchRoot, cancellationToken);
        }
        finally
        {
            ArchiveFiles.TryDeleteFile(tempCab);
        }
    }

    private static async Task ExtractCabFileAsync(
        string cabPath,
        List<PlannedFile> mediaFiles,
        HashSet<string> extracted,
        string archiveName,
        SevenZip sevenZip,
        string scratchRoot,
        CancellationToken cancellationToken)
    {
        var cabStaging = Path.Combine(scratchRoot, $"msi-stage-{Guid.NewGuid():N}");
        Directory.CreateDirectory(cabStaging);
        try
        {
            var entries = await sevenZip.ListAsync(cabPath, cancellationToken);
            ArchiveSafety.CheckListing(entries, archiveName, cabStaging);
            var links = entries.Where(e => e.IsSymbolicLink).Select(e => e.Path).ToList();
            await sevenZip.ExtractAsync(cabPath, cabStaging, links, scratchRoot, cancellationToken);
            ArchiveSafety.RemoveLinks(cabStaging);

            // CAB entries inside MSI are named by the File table's File key.
            var byKey = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var file in Directory.EnumerateFiles(cabStaging, "*", SearchOption.AllDirectories))
            {
                var rel = Path.GetRelativePath(cabStaging, file).Replace('\\', '/');
                byKey.TryAdd(rel, file);
            }

            foreach (var item in mediaFiles)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!byKey.TryGetValue(item.Row.FileKey, out var extractedFile) || !File.Exists(extractedFile))
                    continue;
                Directory.CreateDirectory(Path.GetDirectoryName(item.DestinationPath)!);
                MoveFile(extractedFile, ArchiveFiles.UniquePath(item.DestinationPath));
                extracted.Add(item.Row.FileKey);
            }
        }
        finally
        {
            ArchiveFiles.TryDeleteFolder(cabStaging);
        }
    }

    /// <summary>
    /// Resolves an external CAB name beside the MSI: only a bare file name inside <paramref name="msiDirectory"/> is
    /// accepted; anything with path separators or traversal is ignored.
    /// </summary>
    private static string? TryResolveExternalCab(string msiDirectory, string cabinet)
    {
        if (cabinet.Length == 0
            || cabinet is "." or ".."
            || cabinet.IndexOfAny(['/', '\\', ':']) >= 0
            || !string.Equals(Path.GetFileName(cabinet), cabinet, StringComparison.Ordinal))
        {
            return null;
        }

        var fullDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(msiDirectory));
        var candidate = Path.GetFullPath(Path.Combine(fullDir, cabinet));
        if (!candidate.StartsWith(fullDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            return null;
        if (!File.Exists(candidate) || File.GetAttributes(candidate).HasFlag(FileAttributes.ReparsePoint))
            return null;
        return candidate;
    }

    private static string ResolveRelativePath(
        MsiFileRow file,
        Dictionary<string, MsiComponentRow> components,
        Dictionary<string, MsiDirectoryRow> directories)
    {
        var segments = new List<string>();
        if (components.TryGetValue(file.Component, out var component))
            CollectDirectorySegments(component.Directory, directories, segments);
        segments.Add(LongName(file.FileName));
        return string.Join('/', segments);
    }

    private static void CollectDirectorySegments(
        string directoryId,
        Dictionary<string, MsiDirectoryRow> directories,
        List<string> target)
    {
        var chain = new List<string>();
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var current = directoryId;

        while (!string.IsNullOrEmpty(current) && visited.Add(current) && directories.TryGetValue(current, out var row))
        {
            // The root directory (no parent or self-parent, e.g. TARGETDIR/SourceDir) maps to the output folder itself.
            if (string.IsNullOrEmpty(row.Parent) || string.Equals(row.Parent, row.Directory, StringComparison.Ordinal))
                break;

            var name = SourceDirectoryName(row.DefaultDir);
            if (name.Length > 0 && name != ".")
                chain.Add(name);
            current = row.Parent;
        }

        chain.Reverse();
        target.AddRange(chain);
    }

    /// <summary>Source part of DefaultDir ("target:source"), then the long half of "short|long".</summary>
    internal static string SourceDirectoryName(string defaultDir)
    {
        var colon = defaultDir.IndexOf(':');
        var source = colon >= 0 ? defaultDir[(colon + 1)..] : defaultDir;
        return LongName(source);
    }

    /// <summary>Long half of an MSI "short|long" filename, or the whole string when there is no "|" separator.</summary>
    internal static string LongName(string value)
    {
        var pipe = value.IndexOf('|');
        return pipe >= 0 && pipe + 1 < value.Length ? value[(pipe + 1)..] : pipe >= 0 ? value[..pipe] : value;
    }

    private static void MoveFile(string source, string destination)
    {
        try
        {
            File.Move(source, destination);
        }
        catch (IOException)
        {
            File.Copy(source, destination, overwrite: false);
            ArchiveFiles.TryDeleteFile(source);
        }
    }

    private static SevenZip RequireSevenZip(SevenZip? sevenZip) =>
        sevenZip ?? throw new InvalidOperationException("7-Zip was not found (engines/7zip).");
}
