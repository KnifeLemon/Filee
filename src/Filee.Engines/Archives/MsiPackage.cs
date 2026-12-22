// Extracts files from a Windows Installer (.msi) package with their real names and administrative-image folder layout
// by reading the MSI database tables and unpacking embedded or neighbouring CAB archives with Filee's own CabReader; only
// what that can't decode (Quantum) needs the optional 7-Zip. Nothing is run.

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
    /// <param name="sevenZip">The optional 7-Zip, or null when it isn't installed.</param>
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
        var resolvedDirectories = new Dictionary<string, (string Path, int Hops)>(StringComparer.Ordinal);
        var planned = new List<PlannedFile>(db.Files.Count);
        foreach (var file in db.Files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var relative = ResolveRelativePath(file, components, directories, resolvedDirectories, archiveName);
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

        var extracted = new HashSet<string>(StringComparer.Ordinal); // File keys are case-sensitive
        // Files whose medium names a cabinet: their bytes are only ever taken from that cabinet, never from a file
        // that happens to sit beside the .msi under the same name.
        var inCabinets = new HashSet<string>(StringComparer.Ordinal);
        var mediaList = db.Media.OrderBy(m => m.LastSequence).ThenBy(m => m.DiskId).ToList();
        var plannedBySequence = planned.OrderBy(f => f.Row.Sequence).ToList();

        var cabinetGroups = new List<(string Cabinet, List<PlannedFile> Files)>();
        var cabinetGroupByName = new Dictionary<string, List<PlannedFile>>(StringComparer.OrdinalIgnoreCase);
        var fileIndex = 0;

        foreach (var media in mediaList)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var start = fileIndex;
            while (fileIndex < plannedBySequence.Count && plannedBySequence[fileIndex].Row.Sequence <= media.LastSequence)
                fileIndex++;

            if (fileIndex == start || string.IsNullOrWhiteSpace(media.Cabinet))
                continue;

            var cabinet = media.Cabinet.Trim();
            if (!cabinetGroupByName.TryGetValue(cabinet, out var group))
            {
                group = [];
                cabinetGroupByName[cabinet] = group;
                cabinetGroups.Add((cabinet, group));
            }
            for (var i = start; i < fileIndex; i++)
            {
                var file = plannedBySequence[i];
                group.Add(file);
                inCabinets.Add(file.Row.FileKey);
            }
        }

        foreach (var (cabinet, mediaFiles) in cabinetGroups)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (cabinet.StartsWith('#'))
            {
                var streamName = cabinet[1..];
                if (!embeddedStreams.ContainsKey(streamName))
                    continue;
                await ExtractEmbeddedCabAsync(
                    compound, embeddedStreams, streamName, mediaFiles, extracted, archiveName,
                    sevenZip, scratchRoot, streamLimit, cancellationToken);
            }
            else if (CabReader.FindBeside(msiDirectory, cabinet) is { } externalCab)
            {
                await ExtractCabFileAsync(
                    externalCab, name => CabReader.FindBeside(msiDirectory, name), mediaFiles, extracted, archiveName,
                    sevenZip, scratchRoot, cancellationToken);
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
                || HasLinkBelow(fullMsiDirectory, sourcePath))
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

    /// <summary>
    /// Copies the embedded cabinet <paramref name="streamName"/> out and unpacks it, with the embedded cabinets its files
    /// go on in.
    /// </summary>
    private static async Task ExtractEmbeddedCabAsync(
        CompoundFile compound,
        Dictionary<string, CompoundStreamEntry> embeddedStreams,
        string streamName,
        List<PlannedFile> mediaFiles,
        HashSet<string> extracted,
        string archiveName,
        SevenZip? sevenZip,
        string scratchRoot,
        Func<string, long>? streamLimit,
        CancellationToken cancellationToken)
    {
        var limit = (streamLimit ?? ArchiveSafety.StreamLimit)(scratchRoot);
        var copies = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            await ExtractCabFileAsync(CopyOut(streamName)!, CopyOut, mediaFiles, extracted, archiveName, sevenZip, scratchRoot, cancellationToken);
        }
        finally
        {
            foreach (var copy in copies.Values)
                ArchiveFiles.TryDeleteFile(copy);
        }

        string? CopyOut(string name)
        {
            if (copies.TryGetValue(name, out var copy))
                return copy;
            if (!embeddedStreams.TryGetValue(name, out var stream))
                return null;
            ArchiveSafety.EnsureRoom(stream.Size, scratchRoot, archiveName);
            copy = copies[name] = Path.Combine(scratchRoot, $"msi-cab-{Guid.NewGuid():N}.cab");
            using var output = new FileStream(copy, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16);
            compound.CopyTo(stream, output, limit, cancellationToken);
            return copy;
        }
    }

    /// <summary>
    /// Unpacks the files of <paramref name="mediaFiles"/> the cabinet (or its set) holds and moves them to their places.
    /// </summary>
    /// <param name="findCabinet">The path of another cabinet of its set by name, or null.</param>
    private static async Task ExtractCabFileAsync(
        string cabPath,
        Func<string, string?> findCabinet,
        List<PlannedFile> mediaFiles,
        HashSet<string> extracted,
        string archiveName,
        SevenZip? sevenZip,
        string scratchRoot,
        CancellationToken cancellationToken)
    {
        var cabStaging = Path.Combine(scratchRoot, $"msi-stage-{Guid.NewGuid():N}");
        Directory.CreateDirectory(cabStaging);
        try
        {
            // CAB entries inside MSI are named by the File table's File key.
            var keys = mediaFiles.Select(f => f.Row.FileKey).Where(key => !extracted.Contains(key)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            IReadOnlyList<(string Name, string Path)> files;
            try
            {
                files = await Task.Run(() => CabReader.Extract(cabPath, archiveName, cabStaging, findCabinet, keys.Contains, cancellationToken), cancellationToken);
            }
            catch (Exception ex) when (ArchiveSafety.IsDamage(ex) && sevenZip is not null)
            {
                ArchiveFiles.TryDeleteFolder(cabStaging);
                Directory.CreateDirectory(cabStaging);
                files = await ExtractWithSevenZipAsync(sevenZip, cabPath, cabStaging, archiveName, scratchRoot, cancellationToken);
            }
            catch (Exception ex) when (ArchiveSafety.IsDamage(ex))
            {
                throw ArchiveExtractor.Explain(ex, archiveName, sevenZipWouldTry: true);
            }

            var byKey = new Dictionary<string, string>(StringComparer.Ordinal);
            var byAnyCase = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (name, path) in files)
            {
                byKey.TryAdd(name, path);
                byAnyCase.TryAdd(name, path);
            }

            foreach (var item in mediaFiles)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var key = item.Row.FileKey;
                if (extracted.Contains(key)
                    || !byKey.TryGetValue(key, out var extractedFile) && !byAnyCase.TryGetValue(key, out extractedFile)
                    || !File.Exists(extractedFile))
                {
                    continue;
                }
                Directory.CreateDirectory(Path.GetDirectoryName(item.DestinationPath)!);
                MoveFile(extractedFile, ArchiveFiles.UniquePath(item.DestinationPath));
                extracted.Add(key);
            }
        }
        finally
        {
            ArchiveFiles.TryDeleteFolder(cabStaging);
        }
    }

    private static async Task<IReadOnlyList<(string Name, string Path)>> ExtractWithSevenZipAsync(
        SevenZip sevenZip,
        string cabPath,
        string cabStaging,
        string archiveName,
        string scratchRoot,
        CancellationToken cancellationToken)
    {
        var entries = await sevenZip.ListAsync(cabPath, cancellationToken);
        ArchiveSafety.CheckListing(entries, archiveName, new FileInfo(cabPath).Length, cabStaging);
        var links = entries.Where(e => e.IsSymbolicLink).Select(e => e.Path).ToList();
        await sevenZip.ExtractAsync(cabPath, cabStaging, links, scratchRoot, cancellationToken);
        ArchiveSafety.RemoveLinks(cabStaging);
        return [.. Directory.EnumerateFiles(cabStaging, "*", SearchOption.AllDirectories)
            .Select(file => (Path.GetRelativePath(cabStaging, file).Replace('\\', '/'), file))];
    }

    /// <summary>
    /// True if <paramref name="fullPath"/> or any directory strictly between <paramref name="rootDirectory"/> and
    /// <paramref name="fullPath"/> is a reparse point (symbolic link or junction).
    /// </summary>
    private static bool HasLinkBelow(string rootDirectory, string fullPath)
    {
        var current = Path.TrimEndingDirectorySeparator(fullPath);
        while (!string.IsNullOrEmpty(current)
            && !string.Equals(current, rootDirectory, StringComparison.OrdinalIgnoreCase))
        {
            if (File.GetAttributes(current).HasFlag(FileAttributes.ReparsePoint))
                return true;
            var parent = Path.GetDirectoryName(current);
            if (string.Equals(parent, current, StringComparison.OrdinalIgnoreCase))
                break;
            current = parent;
        }
        return !string.Equals(current, rootDirectory, StringComparison.OrdinalIgnoreCase);
    }

    private static string ResolveRelativePath(
        MsiFileRow file,
        Dictionary<string, MsiComponentRow> components,
        Dictionary<string, MsiDirectoryRow> directories,
        Dictionary<string, (string Path, int Hops)> resolvedDirectories,
        string archiveName)
    {
        var fileName = LongName(file.FileName);
        if (!components.TryGetValue(file.Component, out var component))
            return fileName;
        var dirPath = ResolveDirectoryPath(component.Directory, directories, resolvedDirectories, archiveName);
        return dirPath.Length == 0 ? fileName : $"{dirPath}/{fileName}";
    }

    private static string ResolveDirectoryPath(
        string directoryId,
        Dictionary<string, MsiDirectoryRow> directories,
        Dictionary<string, (string Path, int Hops)> cache,
        string archiveName)
    {
        if (cache.TryGetValue(directoryId, out var cached))
            return cached.Path;

        var walk = new List<(string Id, string Name)>();
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var current = directoryId;
        var basePath = "";
        var baseHops = 0;

        while (!string.IsNullOrEmpty(current))
        {
            if (cache.TryGetValue(current, out var hit))
            {
                basePath = hit.Path;
                baseHops = hit.Hops;
                break;
            }
            if (!visited.Add(current) || !directories.TryGetValue(current, out var row))
                break;
            // The root directory (no parent or self-parent, e.g. TARGETDIR/SourceDir) maps to the output folder itself.
            if (string.IsNullOrEmpty(row.Parent) || string.Equals(row.Parent, row.Directory, StringComparison.Ordinal))
                break;
            if (walk.Count >= ArchiveSafety.MaxPathDepth)
                throw ArchiveSafety.TooDeep(archiveName);

            var name = SourceDirectoryName(row.DefaultDir);
            walk.Add((current, name is "" or "." ? "" : name));
            current = row.Parent;
        }

        if (baseHops + walk.Count > ArchiveSafety.MaxPathDepth)
            throw ArchiveSafety.TooDeep(archiveName);

        var path = basePath;
        var hops = baseHops;
        for (var i = walk.Count - 1; i >= 0; i--)
        {
            var (id, name) = walk[i];
            if (name.Length > 0)
                path = path.Length == 0 ? name : $"{path}/{name}";
            hops++;
            cache[id] = (path, hops);
        }

        cache.TryAdd(directoryId, (path, hops));
        return path;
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
}
