// Classifies interrupted files and identifies the staging paths that belong to their journal.

using Filee.Core.History;
using Filee.Core.Platform;

namespace Filee.Core.Conversion;

/// <summary>What Filee knows about one input when inspecting an interrupted batch.</summary>
public enum BatchRecoveryState
{
    /// <summary>The original input can be converted.</summary>
    Pending,
    /// <summary>The published output still matches the saved size and timestamp.</summary>
    Complete,
    /// <summary>The original input path is missing.</summary>
    MissingSource,
    /// <summary>The input's size or timestamp changed, or the path is now a directory.</summary>
    ChangedSource,
    /// <summary>A previously published output disappeared.</summary>
    MissingOutput,
    /// <summary>The destination is occupied and Filee cannot confirm it is the saved output.</summary>
    DestinationConflict,
    /// <summary>The original input cannot be inspected.</summary>
    SourceUnavailable,
}

/// <summary>Recovery status for one original input, in batch order.</summary>
public sealed record BatchRecoveryFile(string SourcePath, BatchRecoveryState State, string? OutputPath);

/// <summary>A batch available for the user to review, resume, or dismiss.</summary>
public sealed record InterruptedBatch(Guid Id, DateTime CreatedAt, string PresetName, IReadOnlyList<BatchRecoveryFile> Files);

internal static class BatchRecovery
{
    internal static string TemporaryPath(Guid id, string destination) =>
        Path.Combine(Path.GetDirectoryName(destination)!, $".filee-{id:N}-{Guid.NewGuid():N}.part{Path.GetExtension(destination)}");

    internal static BatchRecoveryFile[] Inspect(Guid id, SavedBatchProgress saved)
    {
        var latest = new BatchProgressRecord?[saved.Header.Sources.Length];
        foreach (var record in saved.Records)
        {
            if (IsOwnedTemporary(id, record))
                latest[record.SourceIndex] = record;
        }
        return saved.Header.Sources.Select((source, index) => InspectFile(source, latest[index])).ToArray();
    }

    private static BatchRecoveryFile InspectFile(BatchProgressSource source, BatchProgressRecord? record)
    {
        var output = record?.Output;
        if (record is not null && output is not null)
        {
            // The stage file is gone after a successful move. If it still exists and the final name is taken,
            // someone else may have created that file in the gap between the ready record and the move.
            try
            {
                if ((record.Stage == BatchProgressStage.Published ||
                        record.Stage == BatchProgressStage.Ready && !Occupied(record.TemporaryPath)) && output.Unchanged())
                    return new(source.Path, BatchRecoveryState.Complete, output.Path);
                if (Occupied(output.Path))
                    return new(source.Path, BatchRecoveryState.DestinationConflict, output.Path);
                if (record.Stage == BatchProgressStage.Published)
                    return new(source.Path, BatchRecoveryState.MissingOutput, output.Path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return new(source.Path, BatchRecoveryState.DestinationConflict, output.Path);
            }
        }

        return new(source.Path, CheckSource(source), output?.Path);
    }

    internal static BatchRecoveryState CheckSource(BatchProgressSource source)
    {
        try
        {
            var info = new FileInfo(source.Path);
            // Reading the attributes first lets us distinguish access errors from a missing file.
            if ((File.GetAttributes(source.Path) & FileAttributes.Directory) != 0)
                return BatchRecoveryState.ChangedSource;
            return info.Length == source.Length && info.LastWriteTimeUtc == source.WrittenUtc
                ? BatchRecoveryState.Pending : BatchRecoveryState.ChangedSource;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return BatchRecoveryState.MissingSource;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return BatchRecoveryState.SourceUnavailable;
        }
    }

    internal static IEnumerable<string> OwnedTemporaryPaths(Guid id, SavedBatchProgress saved) =>
        saved.Records.Where(record => IsOwnedTemporary(id, record))
            .Select(record => record.TemporaryPath).Distinct(FileSystemPaths.Comparer);

    private static bool IsOwnedTemporary(Guid id, BatchProgressRecord record)
    {
        var temporary = record.TemporaryPath;
        var destination = record.Output?.Path;
        if (string.IsNullOrEmpty(temporary) || string.IsNullOrEmpty(destination) ||
            !Path.IsPathFullyQualified(temporary) || !Path.IsPathFullyQualified(destination) ||
            !FileSystemPaths.Comparer.Equals(Path.GetFullPath(temporary), temporary) ||
            !FileSystemPaths.Comparer.Equals(Path.GetFullPath(destination), destination) ||
            !FileSystemPaths.Comparer.Equals(Path.GetDirectoryName(temporary), Path.GetDirectoryName(destination)) ||
            FileSystemPaths.Comparer.Equals(temporary, destination))
            return false;

        var prefix = $".filee-{id:N}-";
        var extension = $".part{Path.GetExtension(destination)}";
        var name = Path.GetFileName(temporary);
        return name.Length == prefix.Length + 32 + extension.Length &&
               name.StartsWith(prefix, StringComparison.Ordinal) && name.EndsWith(extension, StringComparison.Ordinal) &&
               Guid.TryParseExact(name.AsSpan(prefix.Length, 32), "N", out _);
    }

    private static bool Occupied(string path)
    {
        try
        {
            // Also recognizes a directory or a broken link occupying the name.
            File.GetAttributes(path);
            return true;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }
    }
}
