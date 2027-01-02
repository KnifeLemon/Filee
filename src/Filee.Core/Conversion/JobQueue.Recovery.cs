// Creates, inspects and reopens batch journals without letting storage failures stop conversions.

using System.Text.Json;
using System.Threading.Channels;
using Filee.Core.Formats;
using Filee.Core.History;
using Filee.Core.Presets;
using Filee.Core.Settings;
using Microsoft.Extensions.Logging;

namespace Filee.Core.Conversion;

public sealed partial class JobQueue
{
    private readonly UserDataStore? _userData;
    private readonly HashSet<Guid> _activeJournals = [];

    /// <summary>Inspects interrupted batches. This does not enqueue any conversions.</summary>
    public IReadOnlyList<InterruptedBatch> GetInterruptedBatches()
    {
        if (_userData is not { Settings.KeepHistory: true } store)
            return [];

        lock (_activeJournals)
        {
            List<InterruptedBatch> batches = [];
            try
            {
                foreach (var id in store.BatchProgressIds())
                {
                    if (_activeJournals.Contains(id))
                        continue;
                    try
                    {
                        if (BatchProgressJournal.ReadInterrupted(store.BatchProgressPath(id)) is { } saved &&
                            CanRecover(saved.Header.Preset, saved.Header.Sources.Select(source => source.Path)))
                            batches.Add(new(id, saved.Header.CreatedAt, DisplayName(saved.Header), BatchRecovery.Inspect(id, saved)));
                    }
                    catch (Exception ex) when (RecoveryStorageFailure(ex))
                    {
                        _log.LogDebug(ex, "Could not read interrupted batch {Batch}", id);
                    }
                }
            }
            catch (Exception ex) when (RecoveryStorageFailure(ex))
            {
                _log.LogWarning(ex, "Could not list interrupted batches");
            }

            return batches.OrderByDescending(batch => batch.CreatedAt).ToArray();
        }
    }

    /// <summary>Explicitly resumes the inputs that are still eligible, in their original batch slots.</summary>
    public ConversionJob? ResumeBatch(Guid id)
    {
        if (_userData is not { Settings.KeepHistory: true } store)
            return null;

        ConversionJob? job = null;
        lock (_activeJournals)
        {
            if (_activeJournals.Contains(id))
                return null;

            BatchProgressJournal? journal = null;
            try
            {
                journal = store.ReopenBatchProgress(id, out var saved);
                if (journal is null || saved is null)
                    return null;
                var header = saved.Header;
                var sources = header.Sources.Select(source => source.Path).ToArray();
                if (!CanRecover(header.Preset, sources))
                    return null;
                var plan = BatchRecovery.Inspect(id, saved);
                if (!plan.Any(file => file.State == BatchRecoveryState.Pending))
                    return null;

                job = new ConversionJob(sources, header.Preset, DisplayName(header))
                {
                    CreatedAt = header.CreatedAt == default ? DateTime.Now : header.CreatedAt,
                    Recovery = new RecoveryRun(id, journal, _log)
                    {
                        Saved = saved,
                        Plan = plan,
                    },
                };
                _activeJournals.Add(id);
                journal = null; // The queue now owns the writer.
            }
            catch (Exception ex) when (RecoveryStorageFailure(ex))
            {
                _log.LogWarning(ex, "Could not resume interrupted batch {Batch}", id);
            }
            finally
            {
                if (journal is not null)
                    CloseRecovery(journal.DisposeAsync().AsTask());
            }
        }

        return job is null ? null : EnqueueJob(job);
    }

    /// <summary>Forgets an interrupted batch and removes its recorded temporary outputs.</summary>
    public bool DismissBatch(Guid id)
    {
        if (_userData is not { Settings.KeepHistory: true } store)
            return false;

        lock (_activeJournals)
        {
            if (_activeJournals.Contains(id))
                return false;
            try
            {
                var journal = store.ReopenBatchProgress(id, out var saved);
                if (journal is null || saved is null)
                    return false;
                try
                {
                    DeleteRecordedTemps(id, saved);
                }
                finally
                {
                    journal.CompleteAsync().GetAwaiter().GetResult();
                }
                return true;
            }
            catch (Exception ex) when (RecoveryStorageFailure(ex))
            {
                _log.LogWarning(ex, "Could not dismiss interrupted batch {Batch}", id);
                return false;
            }
        }
    }

    private RecoveryRun? StartRecovery(ConversionJob job, RoutePlanner planner)
    {
        if (_userData is not { Settings.KeepHistory: true } store || !job.RecordBatchProgress || job.Fetcher is not null ||
            job.Files.Count < 2 || job.Files.Any(file => file.IsFolder))
            return null;

        lock (_activeJournals)
        {
            try
            {
                if (!CanRecover(job.Preset, job.Files.Select(file => file.SourcePath)))
                    return null;
                var sources = new List<BatchProgressSource>(job.Files.Count);
                foreach (var file in job.Files)
                {
                    var source = new FileInfo(file.SourcePath);
                    var format = FormatRegistry.Detect(source.Name)!.Id;
                    if (!source.Exists || planner.Plan(format, job.Preset.TargetFormat)?.Steps is not
                            [{ Converter.Id: MagickConverterId }])
                        return null;
                    sources.Add(new(source.FullName, source.Length, source.LastWriteTimeUtc));
                }
                var journal = store.StartBatchProgress(job.Preset, sources, job.CreatedAt, job.PresetDisplayName);
                if (journal is null)
                    return null;
                var id = Guid.ParseExact(Path.GetFileNameWithoutExtension(journal.Path)["batch-progress-".Length..], "N");
                _activeJournals.Add(id);
                return new(id, journal, _log);
            }
            catch (Exception ex) when (RecoveryStorageFailure(ex))
            {
                _log.LogWarning(ex, "Could not save batch progress for job {Job}", job.Id);
                return null;
            }
        }
    }

    private async Task FinishRecoveryAsync(RecoveryRun recovery, bool discard)
    {
        try
        {
            // A deliberate Cancel forgets the batch, just like Dismiss. An unexpected stop leaves the journal.
            if (!discard)
                await recovery.Journal.DisposeAsync();
            else
            {
                try
                {
                    if (recovery.Saved is { } saved)
                        DeleteRecordedTemps(recovery.Id, saved);
                }
                finally
                {
                    await recovery.Journal.CompleteAsync();
                }
            }
        }
        catch (Exception ex) when (RecoveryStorageFailure(ex))
        {
            _log.LogWarning(ex, "Could not close batch progress for {Batch}", recovery.Id);
        }
        finally
        {
            lock (_activeJournals)
                _activeJournals.Remove(recovery.Id);
        }
    }

    private void DeleteRecordedTemps(Guid id, SavedBatchProgress saved)
    {
        foreach (var path in BatchRecovery.OwnedTemporaryPaths(id, saved))
            DeleteStagedFile(path);
    }

    private void DeleteStagedFile(string path)
    {
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.LogWarning(ex, "Could not remove a temporary conversion output");
        }
    }

    private void CloseRecovery(Task close)
    {
        try { close.GetAwaiter().GetResult(); }
        catch (Exception ex) when (RecoveryStorageFailure(ex))
        {
            _log.LogDebug(ex, "Could not close an interrupted batch journal");
        }
    }

    private static string DisplayName(BatchProgressHeader header) => header.PresetDisplayName ?? header.Preset.Name;

    private static bool CanRecover(Preset preset, IEnumerable<string> sources)
    {
        // Start with ordinary image conversions through Magick. Other routes can allocate directories, sidecars,
        // multiple outputs or derived sources and need their own eligibility rules.
        var output = preset.Output;
        return preset.TargetFormat is "jpg" or "png" or "webp" or "bmp" &&
               !preset.IsCopyToFolder && !preset.IsRunProgram && !preset.IsTool && !preset.IsGroup && !preset.JoinsImages && !preset.StacksBands &&
               !preset.Upscale.Enabled && !preset.EditsMetadata && !preset.Translate.Enabled &&
               !preset.Image.HasFrame && !preset.Image.HasAnnotations && !preset.Image.HidesAreas && !preset.Image.AddsBackdrop &&
               string.IsNullOrEmpty(preset.Pdf.Password) && !preset.Pdf.PasswordLeftOut &&
               output.Conflict is ConflictPolicy.Rename or ConflictPolicy.Skip &&
               !output.AskEveryTime && !output.ZipResult && !output.ReplaceOriginal && !output.TrashOriginalAfterConvert &&
               !output.MoveInsteadOfCopy && output.ConfirmedPath is null && output.SourceFolder is null &&
               output.SourceFolders is null && output.SourceNames is null &&
               !(output.Location == OutputLocation.Subfolder && output.SubfolderOnlyForSeveralFiles) &&
               (output.Location != OutputLocation.CustomFolder || IsLocalPath(output.CustomFolder)) &&
               sources.All(path => IsLocalPath(path) && FormatRegistry.Detect(path)?.Id is "jpg" or "png" or "webp" or "bmp");
    }

    private static bool IsLocalPath(string path)
    {
        if (!Path.IsPathFullyQualified(path))
            return false;
        if (!OperatingSystem.IsWindows())
            return true;
        var root = Path.GetPathRoot(path)!;
        return !root.StartsWith(@"\\", StringComparison.Ordinal) && new DriveInfo(root).DriveType != DriveType.Network;
    }

    private static bool RecoveryStorageFailure(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or
            ChannelClosedException or OperationCanceledException or ArgumentException or NotSupportedException;

    internal sealed class RecoveryRun(Guid id, BatchProgressJournal journal, ILogger log)
    {
        private readonly object _journalLock = new();
        private Task? _abandonment;
        internal Guid Id => id;
        internal BatchProgressJournal Journal => journal;
        internal SavedBatchProgress? Saved { get; init; }
        internal BatchRecoveryFile[]? Plan { get; init; }

        internal async Task RecordAsync(BatchProgressRecord record)
        {
            if (Volatile.Read(ref _abandonment) is { } abandonment)
            {
                await abandonment.ConfigureAwait(false);
                return;
            }
            try
            {
                await journal.RecordAsync(record).ConfigureAwait(false);
            }
            catch (Exception ex) when (RecoveryStorageFailure(ex))
            {
                log.LogDebug(ex, "Could not record batch progress for {Batch}", id);
                await AbandonAsync().ConfigureAwait(false);
            }
        }

        internal Task AbandonAsync()
        {
            lock (_journalLock)
                return _abandonment ??= RemoveJournalAsync();
        }

        private async Task RemoveJournalAsync()
        {
            try
            {
                await journal.CompleteAsync().ConfigureAwait(false);
            }
            catch (Exception ex) when (RecoveryStorageFailure(ex))
            {
                log.LogWarning(ex, "Could not remove batch progress for {Batch}", id);
            }
        }
    }
}
