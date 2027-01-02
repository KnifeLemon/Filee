// Runs conversion jobs in the background: plans routes, limits engine concurrency,
// allocates output paths and reports progress. UI code only enqueues and listens to events.

using System.Collections.Concurrent;
using System.Threading.Channels;
using Filee.Core.Formats;
using Filee.Core.History;
using Filee.Core.Platform;
using Filee.Core.Presets;
using Filee.Core.Settings;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Filee.Core.Conversion;

/// <summary>Background queue that executes <see cref="ConversionJob"/>s one after another.</summary>
public sealed partial class JobQueue : IAsyncDisposable
{
    private readonly ConverterCatalog _catalog;
    private readonly IPdfMerger? _pdfMerger;
    private readonly IFileCombiner? _combiner;
    private readonly ITiffMerger? _tiffMerger;
    private readonly IMediaJoiner? _mediaJoiner;
    private readonly ILogger _log;
    private readonly Channel<ConversionJob> _channel = Channel.CreateUnbounded<ConversionJob>();
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _engineGates = new();
    private readonly ImageMemoryGate? _imageMemoryGate;
    private const string MagickConverterId = "magick";
    private const long Megabyte = 1024 * 1024;
    /// <summary>How a reserved output path is identified: one name in any case is one reservation.</summary>
    private static readonly StringComparer ReservedPaths = StringComparer.OrdinalIgnoreCase;

    /// <summary>
    /// Output paths handed out and not released yet, with how many conversions hold each. Also the lock for everything
    /// about output paths.
    /// </summary>
    private readonly Dictionary<string, Reservation> _reservedOutputs = new(ReservedPaths);
    /// <summary>Output folders this queue made (a subfolder, a fixed folder that wasn't there): removed again when left empty.</summary>
    private readonly HashSet<string> _madeFolders = new(Platform.FileSystemPaths.Comparer);
    private readonly Task _worker;
    private readonly Func<string, Platform.TrashRefusal?>? _moveToTrash;
    private int _busy;
    /// <summary>The jobs that wait in the queue or run: "Move the original to the Trash" keeps a source another one still lists (#1387).</summary>
    private readonly List<ConversionJob> _live = [];

    /// <param name="catalog">Converters and their priority.</param>
    /// <param name="pdfMerger">Used by "Merge into one PDF" presets.</param>
    /// <param name="log">Optional logger.</param>
    /// <param name="combiner">Used by "Compress into one archive" presets (<see cref="ArchiveOptions.CombineIntoOne"/>).</param>
    /// <param name="tiffMerger">Used by multi-page TIFF presets (<see cref="ImageOptions.MultiPageTiff"/>).</param>
    /// <param name="mediaJoiner">Used by "Merge videos", "Merge audio" and "Video from images" (<see cref="Preset.JoinsIntoOneMedia"/>).</param>
    /// <param name="moveToTrash">
    /// Moves a file to the Recycle Bin / Trash for <see cref="OutputRule.ReplaceOriginal"/>: null when it worked, else
    /// why not. Without it originals are always kept.
    /// </param>
    /// <param name="imageMemoryGate">
    /// Memory-aware concurrency gate for the ImageMagick engine (<c>"magick"</c>); null falls back to the plain
    /// per-engine semaphore.
    /// </param>
    /// <param name="userData">Desktop user data for recovery of interrupted batches.</param>
    public JobQueue(ConverterCatalog catalog, IPdfMerger? pdfMerger = null, ILogger<JobQueue>? log = null, IFileCombiner? combiner = null,
        ITiffMerger? tiffMerger = null, IMediaJoiner? mediaJoiner = null, Func<string, Platform.TrashRefusal?>? moveToTrash = null,
        ImageMemoryGate? imageMemoryGate = null, UserDataStore? userData = null)
    {
        _moveToTrash = moveToTrash;
        _imageMemoryGate = imageMemoryGate;
        _userData = userData;
        _catalog = catalog;
        _pdfMerger = pdfMerger;
        _combiner = combiner;
        _tiffMerger = tiffMerger;
        _mediaJoiner = mediaJoiner;
        _log = log ?? (ILogger)NullLogger.Instance;
        _worker = Task.Run(WorkLoopAsync);
    }

    /// <summary>Raised (on a background thread) whenever a job's state or progress changes.</summary>
    public event EventHandler<ConversionJob>? JobUpdated;

    /// <summary>Raised (on a background thread) once when a job reaches a final state.</summary>
    public event EventHandler<ConversionJob>? JobFinished;

    /// <summary>True while a job waits in the queue or runs (the app frees memory only when this is false).</summary>
    public bool IsBusy => Volatile.Read(ref _busy) > 0;

    /// <summary>Adds a job to the queue and returns it immediately.</summary>
    /// <param name="fetcher">Saves sources that aren't files yet (files from a browser) when the job runs.</param>
    /// <param name="askArchivePassword">Asks for the password of an encrypted archive (#1791); null fails such a file.</param>
    public ConversionJob Enqueue(IReadOnlyList<string> sources, Preset preset, string presetDisplayName, ISourceFetcher? fetcher = null,
        IReadOnlySet<string>? folderSources = null, Func<ArchivePasswordRequest, CancellationToken, Task<string?>>? askArchivePassword = null,
        bool recoverable = false) =>
        EnqueueJob(new ConversionJob(sources, preset, presetDisplayName, fetcher, folderSources)
        {
            AskArchivePassword = askArchivePassword,
            RecordBatchProgress = recoverable,
        });

    private ConversionJob EnqueueJob(ConversionJob job)
    {
        Interlocked.Increment(ref _busy); // until the worker is done with it
        lock (_live)
            _live.Add(job);
        _channel.Writer.TryWrite(job);
        JobUpdated?.Invoke(this, job);
        return job;
    }

    /// <summary>Runs a job to completion on the calling task. Used by tests and by <see cref="Enqueue"/>'s worker.</summary>
    public async Task RunAsync(ConversionJob job)
    {
        Interlocked.Increment(ref _busy);
        lock (_live)
        {
            if (!_live.Contains(job))
                _live.Add(job);
        }
        try
        {
            await RunJobAsync(job);
        }
        finally
        {
            lock (_live)
                _live.Remove(job);
            Interlocked.Decrement(ref _busy);
        }
    }

    private async Task RunJobAsync(ConversionJob job)
    {
        job.State = JobState.Running;
        Notify(job);

        var workDir = Path.Combine(DefaultWorkRoot, job.Id);
        var recovery = job.Recovery;
        var finishedNormally = false;
        try
        {
            Directory.CreateDirectory(workDir);
            if (job.Fetcher is { } fetcher)
                await FetchSourcesAsync(job, fetcher);

            if (job.Preset.IsCopyToFolder)
                await RunCopiesAsync(job);
            else
            {
                var planner = _catalog.CreatePlanner();
                var merge = job.Preset.Pdf.MergeIntoSingle
                            && job.Preset.TargetFormat == "pdf"
                            && (job.Files.Count > 1 || job.Preset.Pdf.InterleaveBacks)
                            && _pdfMerger is not null;
                // Any files, one of them or many, archives or not: they go into the archive as they are.
                var combine = job.Preset.PacksIntoOneArchive && _combiner is not null;

                // One file is enough: a 10-page PDF becomes one 10-page TIFF.
                var multiPageTiff = job.Preset.Image.MultiPageTiff && job.Preset.TargetFormat == "tiff" && _tiffMerger is not null;
                // Clips back to back, or pictures one after the other, in the order they were dropped.
                var join = job.Preset.JoinsIntoOneMedia && _mediaJoiner is not null;
                // Numbered image sequences grouped by folder, prefix and extension, into one video per sequence (#2033).
                var frameSequence = job.Preset.EncodesFrameSequence && _mediaJoiner is not null;
                // One picture and one audio file combined into one video matching the audio's length (#2562).
                var pictureAudioVideo = job.Preset.CombinesPictureAndAudio && _mediaJoiner is not null;
                // One video and its external subtitle files combined into one video (#2563).
                var addSubtitles = job.Preset.AddsSubtitlesToVideo && _mediaJoiner is not null;
                // Pictures one under another or side by side, in the order they were dropped.
                var imageJoiner = job.Preset.JoinsImages ? _catalog.All.OfType<IImageJoiner>().FirstOrDefault() : null;
                // GeoTIFF bands stacked into one multi-band GeoTIFF, in the order they were dropped.
                var bandStacker = job.Preset.StacksBands ? _catalog.All.OfType<IRasterBandStacker>().FirstOrDefault() : null;

                if (pictureAudioVideo)
                    await RunPictureAudioVideoAsync(job, planner, workDir);
                else if (addSubtitles)
                    await RunVideoSubtitlesAsync(job, workDir);
                else if (frameSequence)
                    await RunFrameSequencesAsync(job, planner, workDir);
                else if (join)
                    await RunJoinedMediaAsync(job, planner, workDir);
                else if (imageJoiner is not null)
                    await RunMergedImagesAsync(job, planner, workDir, imageJoiner);
                else if (bandStacker is not null)
                    await RunStackedBandsAsync(job, bandStacker);
                else if (merge)
                    await RunMergedAsync(job, planner, workDir);
                else if (multiPageTiff)
                    await RunMultiPageTiffAsync(job, planner, workDir);
                else if (combine)
                    await RunCombinedAsync(job, workDir);
                else
                {
                    recovery ??= StartRecovery(job, planner);
                    await Parallel.ForEachAsync(
                        job.Files.Select((f, i) => (File: f, Index: i + 1)),
                        new ParallelOptions { MaxDegreeOfParallelism = Environment.ProcessorCount, CancellationToken = CancellationToken.None },
                        async (item, _) =>
                        {
                            if (recovery is { Plan: { } plan, Saved: { } saved } &&
                                (plan[item.Index - 1].State != BatchRecoveryState.Pending ||
                                 BatchRecovery.CheckSource(saved.Header.Sources[item.Index - 1]) != BatchRecoveryState.Pending))
                            {
                                item.File.State = FileState.Skipped;
                                item.File.Progress = 1;
                                Notify(job);
                                return;
                            }
                            await RunFileAsync(job, item.File, item.Index, planner, workDir, finalOutput: true, recovery: recovery);
                        });
                }
            }

            job.State = job.CancellationToken.IsCancellationRequested ? JobState.Cancelled
                : job.Files.All(f => f.State is FileState.Done or FileState.Skipped) ? JobState.Completed
                : job.Files.Any(f => f.State == FileState.Done) ? JobState.CompletedWithErrors
                : JobState.Failed;
            finishedNormally = job.State != JobState.Cancelled;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Job {Job} failed", job.Id);
            job.State = JobState.Failed;
        }
        finally
        {
            if (recovery is not null)
                await FinishRecoveryAsync(recovery, discard: finishedNormally || job.CancellationToken.IsCancellationRequested);
            lock (_reservedOutputs)
            {
                // One allocation is one reservation per file, so a name two files both wrote is released twice. The
                // distinct is per file, with the reservation's own idea of one name: collapsing the whole job would
                // drop one of those two reservations.
                foreach (var output in job.Files.SelectMany(file => file.Outputs.Distinct(ReservedPaths)))
                    Unreserve(output);
                // Folders no running job writes into any more are the user's from now on.
                _madeFolders.RemoveWhere(folder => !HasReservationIn(folder));
            }
            TryDelete(workDir);
            Release(job);
            // Kept only while the conversion runs (#1791): the finished job stays listed, the password doesn't.
            job.ArchivePassword = null;
        }

        Notify(job);
        RaiseFinished(job);
    }

    /// <summary>Share of a fetched file's progress that saving it takes; converting it fills the rest.</summary>
    private const double FetchShare = 0.5;

    /// <summary>
    /// Saves the sources the job's fetcher brings (files dragged from a browser) before anything is converted. A file
    /// that can't be saved fails with its reason; the others still convert.
    /// </summary>
    private async Task FetchSourcesAsync(ConversionJob job, ISourceFetcher fetcher)
    {
        var files = job.Files.Where(f => f.NeedsFetch).ToList();
        await Parallel.ForEachAsync(files, new ParallelOptions { MaxDegreeOfParallelism = 4 }, async (file, _) =>
        {
            file.State = FileState.Running;
            file.Transfer = new TransferProgress(0, null);
            Notify(job);
            var progress = new SyncProgress<TransferProgress>(p =>
            {
                if (file.State != FileState.Running || file.Saved)
                    return;
                file.Transfer = p;
                var value = (p.Fraction ?? 0) * FetchShare;
                if (value > file.Progress)
                    file.Progress = value;
                Notify(job);
            });
            try
            {
                file.SourcePath = await fetcher.FetchAsync(file.SourcePath, progress, job.CancellationToken);
                file.Saved = true;
                file.State = FileState.Pending;
                file.Progress = FetchShare;
            }
            catch (OperationCanceledException)
            {
                file.State = FileState.Cancelled;
            }
            catch (ConversionRefusedException ex)
            {
                _log.LogInformation("Saving {File} was refused: {Reason}", file.SourcePath, ex.Message);
                FailFetch(file, ex.ErrorKey, ex.Detail);
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "Saving {File} failed", file.SourcePath);
                FailFetch(file, "error.web_download_failed", ex.Message);
            }
            Notify(job);
        });

        static void FailFetch(FileResult file, string key, string? detail)
        {
            file.State = FileState.Failed;
            file.ErrorKey = key;
            file.ErrorDetail = detail;
            file.Progress = 1;
        }
    }

    /// <summary>
    /// Reports on the reporting thread, in order: Progress&lt;T&gt; posts to the thread pool, where a late byte count could
    /// land after the file was saved.
    /// </summary>
    private sealed class SyncProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }

    /// <summary>A file that didn't get as far as being converted (saving it failed or was cancelled).</summary>
    private static bool Stopped(FileResult file) => file.State is FileState.Failed or FileState.Cancelled;

    /// <summary>Lets the job's fetcher clean up (originals that aren't kept).</summary>
    private void Release(ConversionJob job)
    {
        try
        {
            job.Fetcher?.Release(job);
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Cleaning up after job {Job} failed", job.Id);
        }
    }

    /// <summary>Applies the preset's PDF finishing (<see cref="PdfOptions.FinishesPdf"/>) to the PDFs among <paramref name="outputs"/>.</summary>
    private async Task FinishPdfsAsync(Preset preset, IReadOnlyList<string> outputs, string named, CancellationToken ct)
    {
        // A retry from history whose preset (and so its password) is gone: no PDF without the password it was meant to have.
        if (preset.Pdf.PasswordLeftOut && preset.Pdf.Password.Length == 0)
            throw new ConversionRefusedException("error.pdf_password_gone");
        if (!preset.Pdf.FinishesPdf || _catalog.All.OfType<IPdfFinisher>().FirstOrDefault() is not { } finisher)
            return;
        foreach (var pdf in outputs.Where(o => FormatRegistry.Detect(o)?.Id == "pdf"))
            await finisher.FinishAsync(pdf, preset.Pdf, Path.GetFileNameWithoutExtension(named), ct);
    }

    /// <summary>
    /// Makes the PDFs among <paramref name="outputs"/> PDF/A when the preset asks for it (<see cref="DocumentOptions.PdfA"/>),
    /// after the finishing, which would undo it. Without Ghostscript they stay as they are and the file says so, rather
    /// than pass for PDF/A. Otherwise the file says when form fields were made page content, which can't be filled in.
    /// </summary>
    /// <param name="changed">Rewritten since the engine wrote it: a PDF/A from LibreOffice no longer is one.</param>
    private async Task ArchivePdfsAsync(Preset preset, IReadOnlyList<string> outputs, FileResult file, string workDir, bool changed,
        CancellationToken ct)
    {
        if (!preset.Document.PdfA)
            return;
        var archiver = _catalog.All.OfType<IPdfArchiver>().FirstOrDefault();
        var notArchived = false;
        var withoutFormFields = false;
        foreach (var pdf in outputs.Where(o => FormatRegistry.Detect(o)?.Id == "pdf"))
        {
            var outcome = archiver is null ? PdfArchiveOutcome.NotArchived : await archiver.ArchiveAsync(pdf, changed, workDir, ct);
            notArchived |= outcome == PdfArchiveOutcome.NotArchived;
            withoutFormFields |= outcome == PdfArchiveOutcome.ArchivedWithoutFormFields;
        }
        // A PDF that didn't become PDF/A matters more than fields that can't be filled in any more.
        if (notArchived)
            file.NoticeKey = "notice.pdfa_needs_ghostscript";
        else if (withoutFormFields)
        {
            file.NoticeKey = "notice.pdfa_form_fields";
            file.NoticeReasonKey = null;
            file.NoticeDetail = null;
        }
    }

    /// <summary>Converts every file to PDF in the work directory, then merges them into one output.</summary>
    private async Task RunMergedAsync(ConversionJob job, RoutePlanner planner, string workDir)
    {
        var interleave = job.Preset.Pdf.InterleaveBacks;
        if (interleave && job.Files.Count != 2)
        {
            foreach (var f in job.Files)
                FailFile(job, f, "error.interleave_two_files", null);
            return;
        }
        var parts = new PdfMergeInput?[job.Files.Count];
        await Parallel.ForEachAsync(Enumerable.Range(0, job.Files.Count),
            new ParallelOptions { MaxDegreeOfParallelism = Environment.ProcessorCount },
            async (i, _) =>
            {
                var file = job.Files[i];
                if (Stopped(file))
                    return;
                // An empty PDF goes the long way, where it fails as empty instead of breaking the whole merge; so does
                // one whose text is recognized first.
                if (FormatRegistry.Detect(file.SourcePath)?.Id == "pdf" && !IsEmptyFile(file.SourcePath) && !job.Preset.RecognizesTextOf("pdf"))
                {
                    // Already a PDF, merged as it is: its pages can't be turned or covered (only images going into it can).
                    if (job.Preset.Image.ReworksPixels)
                        FailUnturned(job, file, "pdf → pdf");
                    else
                        parts[i] = new(file.SourcePath, Path.GetFileName(file.SourcePath));
                    return;
                }
                var produced = await RunFileAsync(job, file, i + 1, planner, workDir, finalOutput: false);
                if (produced.FirstOrDefault() is { } pdfPath)
                    parts[i] = new(pdfPath, Path.GetFileName(file.SourcePath));
            });

        var inputs = parts.OfType<PdfMergeInput>().ToList();
        if (inputs.Count == 0 || job.CancellationToken.IsCancellationRequested)
            return;

        if (interleave)
        {
            // One of the two failed: the other alone is not the document.
            if (inputs.Count != 2)
            {
                foreach (var f in job.Files.Where(f => !Stopped(f)))
                    FailFile(job, f, "error.interleave_two_files", null);
                return;
            }
            inputs[1] = inputs[1] with { Backs = true };
        }
        else if (job.Preset.Pdf.InsertBlankPageBetweenFiles)
        {
            for (var i = 0; i < inputs.Count - 1; i++)
                inputs[i] = inputs[i] with { BlankPageAfter = true };
        }

        var first = job.Files[0];
        var allocator = CreateFinalAllocator(job, first.SourcePath, 1, oneFile: true);
        var output = allocator.Allocate("pdf");
        if (output is null)
        {
            foreach (var f in job.Files) f.State = FileState.Skipped;
            return;
        }

        try
        {
            var pdf = job.Preset.Pdf;
            PdfMergePaper? paper = pdf.NormalizeMergePaper ? new(pdf.MergePaper, pdf.MergeOrientation) : null;
            await _pdfMerger!.MergeAsync(inputs, output, pdf.SourceBookmarks && !interleave, paper, job.CancellationToken);
            // Once for the merged PDF, so its pages are numbered through. PDFsharp wrote it, so it is no PDF/A yet.
            await FinishPdfsAsync(job.Preset, [output], output, job.CancellationToken);
            await ArchivePdfsAsync(job.Preset, [output], first, workDir, changed: true, job.CancellationToken);
        }
        catch (ConversionRefusedException ex)
        {
            // A refusal (a page the paper size can't be fitted to, say) is told on every merged file, as joining does.
            allocator.Discard();
            _log.LogInformation("Merging {Count} file(s) into {Output} was refused: {Reason}", inputs.Count, output, ex.Message);
            foreach (var f in job.Files.Where(f => !Stopped(f)))
                FailFile(job, f, ex.ErrorKey, ex.Detail);
            return;
        }
        catch (OperationCanceledException) when (job.CancellationToken.IsCancellationRequested)
        {
            // Only a real cancel counts: a timeout inside the merger is also an OperationCanceledException and is an error below.
            allocator.Discard();
            foreach (var f in job.Files.Where(f => !Stopped(f)))
                f.State = FileState.Cancelled;
            Notify(job);
            return;
        }
        catch (Exception ex)
        {
            // Disk full, a locked output, a PDF the merger can't read: told on the merged files instead of failing the job silently.
            allocator.Discard();
            _log.LogWarning(ex, "Merging {Count} file(s) into {Output} failed", inputs.Count, output);
            foreach (var f in job.Files.Where(f => !Stopped(f)))
                FailFile(job, f, "error.conversion_failed", ex.Message);
            return;
        }
        first.Outputs.Add(output);
        foreach (var f in job.Files.Where(f => f.State != FileState.Failed))
        {
            f.State = FileState.Done;
            f.Progress = 1;
        }
        Notify(job);
    }

    /// <summary>
    /// Converts every file to TIFF pages in the work directory (a TIFF is taken as it is), then writes them all as one
    /// multi-page TIFF named after the first file.
    /// </summary>
    private async Task RunMultiPageTiffAsync(ConversionJob job, RoutePlanner planner, string workDir)
    {
        var parts = new IReadOnlyList<string>[job.Files.Count];
        await Parallel.ForEachAsync(Enumerable.Range(0, job.Files.Count),
            new ParallelOptions { MaxDegreeOfParallelism = Environment.ProcessorCount },
            async (i, _) =>
            {
                var file = job.Files[i];
                if (Stopped(file))
                    return;
                // A TIFF joins as it is, unless it is to be turned or covered: then it goes through the engine like the rest.
                parts[i] = FormatRegistry.Detect(file.SourcePath)?.Id == "tiff" && !job.Preset.Image.ReworksPixels
                           && !IsEmptyFile(file.SourcePath)
                    ? [file.SourcePath]
                    : await RunFileAsync(job, file, i + 1, planner, workDir, finalOutput: false, intermediate: "tiff");
            });

        var inputs = parts.SelectMany(p => p ?? []).ToList();
        if (inputs.Count == 0 || job.CancellationToken.IsCancellationRequested)
            return;

        var first = job.Files[0];
        var allocator = CreateFinalAllocator(job, first.SourcePath, 1, oneFile: true);
        var output = allocator.Allocate("tiff");
        if (output is null)
        {
            foreach (var f in job.Files) f.State = FileState.Skipped;
            return;
        }

        try
        {
            await _tiffMerger!.MergeAsync(inputs, output, job.Preset.Image, job.CancellationToken);
        }
        catch (OperationCanceledException) when (job.CancellationToken.IsCancellationRequested)
        {
            allocator.Discard();
            foreach (var f in job.Files.Where(f => !Stopped(f)))
                f.State = FileState.Cancelled;
            Notify(job);
            return;
        }
        catch (ConversionRefusedException ex)
        {
            allocator.Discard();
            _log.LogInformation("Merging {Count} file(s) into {Output} was refused: {Reason}", inputs.Count, output, ex.Message);
            foreach (var f in job.Files.Where(f => !Stopped(f)))
                FailFile(job, f, ex.ErrorKey, ex.Detail);
            return;
        }
        catch (Exception ex)
        {
            allocator.Discard();
            _log.LogWarning(ex, "Merging {Count} page(s) into {Output} failed", inputs.Count, output);
            foreach (var f in job.Files.Where(f => !Stopped(f)))
                FailFile(job, f, "error.conversion_failed", ex.Message);
            return;
        }
        // Not checked against the maximum (as before), but a picture under the minimum gets its notice (#662).
        if (SizeLimit.IsUnderMinimum(job.Preset, [output]))
            first.UnderMinimumSize = true;
        first.Outputs.Add(output);
        foreach (var f in job.Files.Where(f => f.State != FileState.Failed))
        {
            f.State = FileState.Done;
            f.Progress = 1;
        }
        Notify(job);
    }

    /// <summary>
    /// Share of a slideshow's (or a merge of pictures') progress that preparing its pictures takes; encoding the video
    /// (or merging) fills the rest.
    /// </summary>
    private const double PicturesReadyShare = 0.3;

    /// <summary>
    /// "Merge videos" / "Merge audio": the videos or audio files go into one file as they are. "Video from images":
    /// every picture becomes PNG in the work directory first (a PNG is taken as it is), with its orientation applied by
    /// the image engines, then the pictures become one video. The output is named after the first file.
    /// </summary>
    private async Task RunJoinedMediaAsync(ConversionJob job, RoutePlanner planner, string workDir)
    {
        var slideshow = job.Preset.Media.Slideshow;
        var target = FormatRegistry.Get(job.Preset.TargetFormat);
        // Before any picture is converted: too many fail at once instead of after minutes of PNG steps. Files whose
        // download already failed don't count.
        var pictures = job.Files.Count(f => !Stopped(f));
        if (slideshow && pictures > MediaOptions.MaxSlides)
        {
            foreach (var f in job.Files.Where(f => !Stopped(f)))
                FailFile(job, f, "error.too_many_pictures", $"{pictures} > {MediaOptions.MaxSlides}");
            return;
        }
        // Songs go under videos only: on their own they would make a video of nothing.
        var withVideo = !slideshow && target.Category == FormatCategory.Video
            && job.Files.Any(f => !Stopped(f) && FormatRegistry.Detect(f.SourcePath)?.Category == FormatCategory.Video);
        var parts = new IReadOnlyList<string>?[job.Files.Count];
        await Parallel.ForEachAsync(Enumerable.Range(0, job.Files.Count),
            new ParallelOptions { MaxDegreeOfParallelism = Environment.ProcessorCount },
            async (i, _) =>
            {
                var file = job.Files[i];
                if (Stopped(file))
                    return;
                var source = FormatRegistry.Detect(file.SourcePath);
                if (source is null)
                {
                    FailFile(job, file, "error.unsupported_source", "." + FormatRegistry.ExtensionOf(file.SourcePath));
                    return;
                }
                if (IsEmptyFile(file.SourcePath))
                {
                    FailFile(job, file, "error.empty_file", null);
                    return;
                }
                if (slideshow)
                {
                    parts[i] = source.Id == "png" && !job.Preset.Image.ReworksPixels
                        ? [file.SourcePath]
                        : await RunFileAsync(job, file, i + 1, planner, workDir, finalOutput: false, intermediate: "png",
                            ceiling: PicturesReadyShare);
                    return;
                }
                // A video's sound can join an audio file, and an audio file plays as music under videos (#1402); a
                // picture, a document or an unopened envelope (.m3u8) joins nothing.
                var isEnvelope = _catalog.All.OfType<IEnvelopeOpener>().Any(o => o.Opens(source.Id));
                var joins = (source.Category == FormatCategory.Video && !isEnvelope)
                    || source.IsSound && (target.IsSound || withVideo);
                if (!joins)
                {
                    FailFile(job, file, "error.no_route", $"{source.Id} → {target.Id}");
                    return;
                }
                parts[i] = [file.SourcePath];
            });

        var joined = job.Files.Where((f, i) => parts[i] is { Count: > 0 } && f.State != FileState.Failed).ToList();
        var inputs = parts.Where(p => p is not null).SelectMany(p => p!).ToList();
        // The merged video is named after its first video, also when a song comes before it in the order.
        if (withVideo && joined.FindIndex(f => FormatRegistry.Detect(f.SourcePath)?.Category == FormatCategory.Video) is > 0 and var video)
        {
            var named = joined[video];
            joined.RemoveAt(video);
            joined.Insert(0, named);
        }
        if (inputs.Count == 0 || job.CancellationToken.IsCancellationRequested)
        {
            Notify(job);
            return;
        }

        await WriteJoinedAsync(job, joined, inputs.Count, target.PrimaryExtension,
            (output, progress) => _mediaJoiner!.JoinAsync(inputs, output, target.Id, job.Preset, workDir, progress, job.CancellationToken,
                key => joined[0].NoticeKey = key));
    }

    /// <summary>Image formats FFmpeg decodes directly in a concat manifest without copying or converting to PNG first.</summary>
    private static readonly HashSet<string> DirectFrameSequenceFormats = new(StringComparer.OrdinalIgnoreCase)
    {
        "png", "jpg", "bmp", "tga", "ppm", "webp",
    };

    /// <summary>
    /// "Frames to video" (#2033): groups dropped image files into numbered sequences by folder, prefix and extension,
    /// sorts each sequence numerically and encodes one video per sequence. Native image formats are passed directly to
    /// FFmpeg without copying; other image/vector formats (or presets that rework pixels) become intermediate PNGs
    /// first. Missing frame numbers produce a finished-job notice on the output's primary file result.
    /// </summary>
    private async Task RunFrameSequencesAsync(ConversionJob job, RoutePlanner planner, string workDir)
    {
        var candidates = new List<(FileResult File, FileFormat Format)>();
        foreach (var file in job.Files)
        {
            if (Stopped(file))
                continue;
            if (file.IsFolder)
            {
                FailFile(job, file, "error.images_only", null);
                continue;
            }
            var source = FormatRegistry.Detect(file.SourcePath);
            if (source is null)
            {
                FailFile(job, file, "error.unsupported_source", "." + FormatRegistry.ExtensionOf(file.SourcePath));
                continue;
            }
            if (IsEmptyFile(file.SourcePath))
            {
                FailFile(job, file, "error.empty_file", null);
                continue;
            }
            if (source.Category is not (FormatCategory.Image or FormatCategory.Vector))
            {
                FailFile(job, file, "error.images_only", null);
                continue;
            }
            candidates.Add((file, source));
        }

        if (candidates.Count == 0 || job.CancellationToken.IsCancellationRequested)
        {
            Notify(job);
            return;
        }

        var plan = FrameSequences.Group(candidates.Select(c => c.File.SourcePath).ToList());
        foreach (var refused in plan.Refused)
            FailFile(job, candidates[refused.SourceIndex].File, refused.ErrorKey, null);

        if (plan.Sequences.Count == 0 || job.CancellationToken.IsCancellationRequested)
        {
            Notify(job);
            return;
        }

        var target = FormatRegistry.Get(job.Preset.TargetFormat);
        var singleSequence = plan.Sequences.Count == 1;

        for (var seqIndex = 0; seqIndex < plan.Sequences.Count; seqIndex++)
        {
            var seq = plan.Sequences[seqIndex];
            var seqItems = seq.Frames.Select(f => candidates[f.SourceIndex]).ToList();
            if (job.CancellationToken.IsCancellationRequested)
            {
                foreach (var (f, _) in seqItems)
                    f.State = FileState.Cancelled;
                continue;
            }

            if (seqItems.Count > MediaOptions.MaxSequenceFrames)
            {
                foreach (var (f, _) in seqItems)
                    FailFile(job, f, "error.too_many_sequence_frames", $"{seqItems.Count} > {MediaOptions.MaxSequenceFrames}");
                continue;
            }

            List<FileResult> joined;
            List<string> inputs;
            if (!job.Preset.Image.ReworksPixels && seqItems.All(x => DirectFrameSequenceFormats.Contains(x.Format.Id)))
            {
                joined = seqItems.Select(x => x.File).ToList();
                inputs = seqItems.Select(x => x.File.SourcePath).ToList();
            }
            else
            {
                var parts = new IReadOnlyList<string>?[seqItems.Count];
                await Parallel.ForEachAsync(Enumerable.Range(0, seqItems.Count),
                    new ParallelOptions { MaxDegreeOfParallelism = Environment.ProcessorCount },
                    async (i, _) =>
                    {
                        var (file, format) = seqItems[i];
                        if (Stopped(file))
                            return;
                        parts[i] = !job.Preset.Image.ReworksPixels && DirectFrameSequenceFormats.Contains(format.Id)
                            ? [file.SourcePath]
                            : await RunFileAsync(job, file, i + 1, planner, workDir, finalOutput: false, intermediate: "png",
                                ceiling: PicturesReadyShare);
                    });

                joined = seqItems.Where((x, i) => parts[i] is { Count: > 0 } && x.File.State != FileState.Failed).Select(x => x.File).ToList();
                inputs = parts.Where(p => p is not null).SelectMany(p => p!).ToList();
                if (inputs.Count < 2 || job.CancellationToken.IsCancellationRequested)
                {
                    if (!job.CancellationToken.IsCancellationRequested && joined.Count == 1)
                        FailFile(job, joined[0], FrameSequences.SingleFrameErrorKey, null);
                    Notify(job);
                    continue;
                }
            }

            await WriteFrameSequenceAsync(job, seq, seqIndex + 1, singleSequence, joined, inputs, target, workDir);
        }
        Notify(job);
    }

    /// <summary>
    /// Encodes one frame sequence to a temporary file in <paramref name="workDir"/> and moves it into the allocated
    /// final path on success so a failure or cancellation never deletes or corrupts an existing output file.
    /// </summary>
    private async Task WriteFrameSequenceAsync(ConversionJob job, FrameSequence seq, int sequenceNumber, bool singleSequence,
        List<FileResult> joined, List<string> inputs, FileFormat target, string workDir)
    {
        var first = joined[0];
        var rule = singleSequence ? ForOneFile(job.Preset.Output) : job.Preset.Output;
        if (rule.SourceFolders?.GetValueOrDefault(Path.GetFullPath(first.SourcePath)) is { } shortcutFolder)
        {
            rule = rule.Clone();
            rule.SourceFolder = shortcutFolder;
        }
        var syntheticSource = Path.Combine(seq.Folder, seq.OutputName + seq.Extension);
        var allocator = new FinalAllocator(this, rule,
            new OutputPathResolver.Tokens(syntheticSource, job.PresetDisplayName, sequenceNumber, job.CreatedAt));
        var extension = target.PrimaryExtension;
        var output = allocator.Allocate(extension);
        if (output is null)
        {
            foreach (var f in joined)
            {
                f.State = FileState.Skipped;
                f.Progress = 1;
            }
            Notify(job);
            return;
        }

        foreach (var f in joined)
            f.State = FileState.Running;
        Notify(job);
        var floor = joined.Min(f => f.Progress);
        var progress = new Progress<double>(p =>
        {
            var value = floor + (1 - floor) * Math.Clamp(p, 0, 1);
            if (value <= first.Progress)
                return;
            foreach (var f in joined)
                f.Progress = value;
            Notify(job);
        });

        var tempOutput = Path.Combine(workDir, $"seq-{sequenceNumber}-{Guid.NewGuid():N}.{extension}");
        try
        {
            await _mediaJoiner!.JoinAsync(inputs, tempOutput, target.Id, job.Preset, workDir, progress, job.CancellationToken);
            SizeLimit.Check(job.Preset, [tempOutput], joined.Select(f => f.SourcePath));
            File.Move(tempOutput, output, overwrite: true);
            if (SizeLimit.IsUnderMinimum(job.Preset, [output]))
                first.UnderMinimumSize = true;
            if (seq.HasMissingFrames)
            {
                first.NoticeKey = FrameSequences.MissingFramesNoticeKey;
                first.NoticeDetail = seq.MissingDetail;
            }
            first.Outputs.Add(output);
            foreach (var f in joined)
            {
                f.State = FileState.Done;
                f.Progress = 1;
            }
        }
        catch (OperationCanceledException)
        {
            TryDeleteTempFile(tempOutput);
            allocator.Discard();
            foreach (var f in joined)
                f.State = FileState.Cancelled;
        }
        catch (ConversionRefusedException ex)
        {
            TryDeleteTempFile(tempOutput);
            allocator.Discard();
            _log.LogInformation("Encoding {Count} frame(s) into {Output} was refused: {Reason}", inputs.Count, output, ex.Message);
            foreach (var f in joined)
                FailFile(job, f, ex.ErrorKey, ex.Detail);
        }
        catch (Exception ex)
        {
            TryDeleteTempFile(tempOutput);
            allocator.Discard();
            _log.LogWarning(ex, "Encoding {Count} frame(s) into {Output} failed", inputs.Count, output);
            foreach (var f in joined)
                FailFile(job, f, "error.conversion_failed", ex.Message);
        }
        Notify(job);
    }

    /// <summary>
    /// "Picture + audio to video" (#2562): validates that the drop is exactly one picture and one audio file (in
    /// either order), converts non-PNG pictures to an intermediate upright PNG so EXIF orientation is honoured, and
    /// encodes to a temporary file in <paramref name="workDir"/> before moving it into the audio-named output path.
    /// </summary>
    private async Task RunPictureAudioVideoAsync(ConversionJob job, RoutePlanner planner, string workDir)
    {
        var active = job.Files.Where(f => !Stopped(f)).ToList();
        if (active.Count == 0 || job.CancellationToken.IsCancellationRequested)
        {
            Notify(job);
            return;
        }

        var folders = active.Where(f => f.IsFolder).Select(f => f.SourcePath).ToHashSet(FileSystemPaths.Comparer);
        var pair = PictureAudioVideo.Plan(active.Select(f => f.SourcePath).ToList(), folders);
        if (pair is null)
        {
            foreach (var f in active)
                FailFile(job, f, PictureAudioVideo.PairErrorKey, null);
            return;
        }

        var pictureFile = active[pair.PictureIndex];
        var audioFile = active[pair.AudioIndex];

        var emptyPicture = IsEmptyFile(pictureFile.SourcePath);
        var emptyAudio = IsEmptyFile(audioFile.SourcePath);
        if (emptyPicture || emptyAudio)
        {
            var detail = emptyPicture && emptyAudio ? null : Path.GetFileName((emptyPicture ? pictureFile : audioFile).SourcePath);
            FailFile(job, pictureFile, "error.empty_file", emptyPicture ? null : detail);
            FailFile(job, audioFile, "error.empty_file", emptyAudio ? null : detail);
            return;
        }

        string pictureInput;
        if (pair.PictureFormat.Id == "png" && !job.Preset.Image.ReworksPixels)
        {
            pictureInput = pictureFile.SourcePath;
        }
        else
        {
            var produced = await RunFileAsync(job, pictureFile, 1, planner, workDir, finalOutput: false, intermediate: "png",
                ceiling: PicturesReadyShare);
            if (job.CancellationToken.IsCancellationRequested)
            {
                foreach (var f in active.Where(f => !Stopped(f)))
                    f.State = FileState.Cancelled;
                Notify(job);
                return;
            }
            if (produced.FirstOrDefault() is not { } png || pictureFile.State == FileState.Failed)
            {
                if (audioFile.State == FileState.Pending)
                    FailFile(job, audioFile, pictureFile.ErrorKey ?? "error.conversion_failed", pictureFile.ErrorDetail);
                Notify(job);
                return;
            }
            pictureInput = png;
        }

        var target = FormatRegistry.Get(job.Preset.TargetFormat);
        var extension = target.PrimaryExtension;
        // Named after the audio file regardless of drop order (consistent with Merge videos naming after the video).
        List<FileResult> joined = [audioFile, pictureFile];
        var allocator = CreateFinalAllocator(job, audioFile.SourcePath, 1, oneFile: true);
        var output = allocator.Allocate(extension);
        if (output is null)
        {
            foreach (var f in joined)
            {
                f.State = FileState.Skipped;
                f.Progress = 1;
            }
            Notify(job);
            return;
        }

        foreach (var f in joined)
            f.State = FileState.Running;
        Notify(job);
        var floor = joined.Min(f => f.Progress);
        var progress = new Progress<double>(p =>
        {
            var value = floor + (1 - floor) * Math.Clamp(p, 0, 1);
            if (value <= audioFile.Progress)
                return;
            foreach (var f in joined)
                f.Progress = value;
            Notify(job);
        });

        var tempOutput = Path.Combine(workDir, $"pav-{Guid.NewGuid():N}.{extension}");
        try
        {
            await _mediaJoiner!.JoinAsync([pictureInput, audioFile.SourcePath], tempOutput, target.Id, job.Preset, workDir,
                progress, job.CancellationToken);
            SizeLimit.Check(job.Preset, [tempOutput], joined.Select(f => f.SourcePath));
            File.Move(tempOutput, output, overwrite: true);
            if (SizeLimit.IsUnderMinimum(job.Preset, [output]))
                audioFile.UnderMinimumSize = true;
            audioFile.Outputs.Add(output);
            foreach (var f in joined)
            {
                f.State = FileState.Done;
                f.Progress = 1;
            }
        }
        catch (OperationCanceledException)
        {
            TryDeleteTempFile(tempOutput);
            allocator.Discard();
            foreach (var f in joined)
                f.State = FileState.Cancelled;
        }
        catch (ConversionRefusedException ex)
        {
            TryDeleteTempFile(tempOutput);
            allocator.Discard();
            _log.LogInformation("Combining picture and audio into {Output} was refused: {Reason}", output, ex.Message);
            foreach (var f in joined)
                FailFile(job, f, ex.ErrorKey, ex.Detail);
        }
        catch (Exception ex)
        {
            TryDeleteTempFile(tempOutput);
            allocator.Discard();
            _log.LogWarning(ex, "Combining picture and audio into {Output} failed", output);
            foreach (var f in joined)
                FailFile(job, f, "error.conversion_failed", ex.Message);
        }
        Notify(job);
    }

    /// <summary>
    /// "Add subtitles to video" (#2563): validates that the drop is exactly one video and one or more subtitle files
    /// (in any order), lets the media joiner mux them as tracks or burn them into the picture, and moves the finished
    /// temporary file into the video-named output path so a failure or cancellation never touches an existing output.
    /// </summary>
    private async Task RunVideoSubtitlesAsync(ConversionJob job, string workDir)
    {
        var active = job.Files.Where(f => !Stopped(f)).ToList();
        if (active.Count == 0 || job.CancellationToken.IsCancellationRequested)
        {
            Notify(job);
            return;
        }

        var folders = active.Where(f => f.IsFolder).Select(f => f.SourcePath).ToHashSet(FileSystemPaths.Comparer);
        var pair = VideoSubtitles.Plan(active.Select(f => f.SourcePath).ToList(), folders);
        if (pair is null)
        {
            foreach (var f in active)
                FailFile(job, f, VideoSubtitles.PairErrorKey, null);
            return;
        }

        var videoFile = active[pair.VideoIndex];
        var subtitleFiles = pair.Subtitles.Select(s => active[s.Index]).ToList();
        var joined = new List<FileResult> { videoFile };
        joined.AddRange(subtitleFiles);

        var empty = joined.FirstOrDefault(f => IsEmptyFile(f.SourcePath));
        if (empty is not null)
        {
            foreach (var f in joined)
                FailFile(job, f, "error.empty_file", Path.GetFileName(empty.SourcePath));
            return;
        }

        var target = FormatRegistry.Get(job.Preset.TargetFormat);
        var extension = target.PrimaryExtension;
        var allocator = CreateFinalAllocator(job, videoFile.SourcePath, 1, oneFile: true);
        var output = allocator.Allocate(extension);
        if (output is null)
        {
            foreach (var f in joined)
            {
                f.State = FileState.Skipped;
                f.Progress = 1;
            }
            Notify(job);
            return;
        }

        foreach (var f in joined)
            f.State = FileState.Running;
        Notify(job);
        var floor = joined.Min(f => f.Progress);
        var progress = new Progress<double>(p =>
        {
            var value = floor + (1 - floor) * Math.Clamp(p, 0, 1);
            if (value <= videoFile.Progress)
                return;
            foreach (var f in joined)
                f.Progress = value;
            Notify(job);
        });

        List<string> inputs = [videoFile.SourcePath, .. subtitleFiles.Select(f => f.SourcePath)];
        var tempOutput = Path.Combine(workDir, $"sub-{Guid.NewGuid():N}.{extension}");
        try
        {
            await _mediaJoiner!.JoinAsync(inputs, tempOutput, target.Id, job.Preset, workDir,
                progress, job.CancellationToken, key => videoFile.NoticeKey = key);
            SizeLimit.Check(job.Preset, [tempOutput], joined.Select(f => f.SourcePath));
            File.Move(tempOutput, output, overwrite: true);
            if (SizeLimit.IsUnderMinimum(job.Preset, [output]))
                videoFile.UnderMinimumSize = true;
            videoFile.Outputs.Add(output);
            foreach (var f in joined)
            {
                f.State = FileState.Done;
                f.Progress = 1;
            }
        }
        catch (OperationCanceledException)
        {
            TryDeleteTempFile(tempOutput);
            allocator.Discard();
            foreach (var f in joined)
                f.State = FileState.Cancelled;
        }
        catch (ConversionRefusedException ex)
        {
            TryDeleteTempFile(tempOutput);
            allocator.Discard();
            _log.LogInformation("Adding subtitles to {Output} was refused: {Reason}", output, ex.Message);
            foreach (var f in joined)
                FailFile(job, f, ex.ErrorKey, ex.Detail);
        }
        catch (Exception ex)
        {
            TryDeleteTempFile(tempOutput);
            allocator.Discard();
            _log.LogWarning(ex, "Adding subtitles to {Output} failed", output);
            foreach (var f in joined)
                FailFile(job, f, "error.conversion_failed", ex.Message);
        }
        Notify(job);
    }

    private static void TryDeleteTempFile(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>
    /// "Merge images": the pictures go, in order, into one image named after the first, in the first one's format for
    /// "same as source" (PNG when that one can't be written). A picture the joiner doesn't read as it is (ICNS, JPEG XR,
    /// SVG, …) becomes a plain PNG in the work directory first; the preset's options apply once, as the pictures merge.
    /// </summary>
    private async Task RunMergedImagesAsync(ConversionJob job, RoutePlanner planner, string workDir, IImageJoiner joiner)
    {
        var plain = new Preset { TargetFormat = "png", Pdf = { RenderDpi = job.Preset.Pdf.RenderDpi } };
        var parts = new (string Path, string Format)?[job.Files.Count];
        await Parallel.ForEachAsync(Enumerable.Range(0, job.Files.Count),
            new ParallelOptions { MaxDegreeOfParallelism = Environment.ProcessorCount },
            async (i, _) =>
            {
                var file = job.Files[i];
                if (Stopped(file))
                    return;
                var source = FormatRegistry.Detect(file.SourcePath);
                if (source is null)
                    FailFile(job, file, "error.unsupported_source", "." + FormatRegistry.ExtensionOf(file.SourcePath));
                else if (IsEmptyFile(file.SourcePath))
                    FailFile(job, file, "error.empty_file", null);
                else if (source.Category is not (FormatCategory.Image or FormatCategory.Vector))
                    FailFile(job, file, "error.images_only", null);
                else if (joiner.CanRead(source.Id))
                    parts[i] = (file.SourcePath, source.Id);
                else if (await RunFileAsync(job, file, i + 1, planner, workDir, finalOutput: false, intermediate: "png",
                             ceiling: PicturesReadyShare, options: plain) is [var png, ..])
                    parts[i] = (png, "png");
            });

        var joined = job.Files.Where((f, i) => parts[i] is not null && f.State != FileState.Failed).ToList();
        var inputs = parts.OfType<(string Path, string Format)>().ToList();
        if (joined.Count == 0 || job.CancellationToken.IsCancellationRequested)
        {
            Notify(job);
            return;
        }

        var target = job.Preset.TargetFormat;
        if (target == BuiltInData.SameAsSource)
            target = FormatRegistry.Detect(joined[0].SourcePath) is { } first && joiner.CanWrite(first.Id) ? first.Id : "png";
        else if (!joiner.CanWrite(target))
        {
            foreach (var f in joined)
                FailFile(job, f, "error.no_route", $"{FormatRegistry.Detect(f.SourcePath)?.Id} → {target}");
            return;
        }

        await WriteJoinedAsync(job, joined, inputs.Count, FormatRegistry.Get(target).PrimaryExtension,
            (output, progress) => joiner.JoinAsync(inputs, output, target, job.Preset.Image, progress, job.CancellationToken));
    }

    /// <summary>
    /// "Stack bands": two or more GeoTIFFs go, in order, into one multi-band GeoTIFF named after the first.
    /// </summary>
    private async Task RunStackedBandsAsync(ConversionJob job, IRasterBandStacker stacker)
    {
        var files = job.Files.Where(f => !Stopped(f)).ToList();
        if (files.Count == 0 || job.CancellationToken.IsCancellationRequested)
        {
            Notify(job);
            return;
        }
        var inputs = files.Select(f => f.SourcePath).ToList();
        await WriteJoinedAsync(job, files, inputs.Count, "tiff",
            (output, progress) => stacker.StackAsync(inputs, output, job.Preset.Image, progress, job.CancellationToken));
    }

    /// <summary>
    /// Writes the one file several sources become (merged videos, merged pictures), named after the first of
    /// <paramref name="joined"/>. Their progress moves together; a write that fails or is cancelled is undone.
    /// </summary>
    /// <param name="write">Writes the file at the path it is given.</param>
    private async Task WriteJoinedAsync(ConversionJob job, List<FileResult> joined, int inputCount, string extension,
        Func<string, IProgress<double>, Task> write)
    {
        var first = joined[0];
        var allocator = CreateFinalAllocator(job, first.SourcePath, 1, oneFile: true);
        var output = allocator.Allocate(extension);
        if (output is null)
        {
            foreach (var f in joined)
            {
                f.State = FileState.Skipped;
                f.Progress = 1;
            }
            Notify(job);
            return;
        }

        foreach (var f in joined)
            f.State = FileState.Running;
        Notify(job);
        var floor = joined.Min(f => f.Progress);
        var progress = new Progress<double>(p =>
        {
            // Reports arrive on the thread pool, possibly out of order: progress only moves forward.
            var value = floor + (1 - floor) * Math.Clamp(p, 0, 1);
            if (value <= first.Progress)
                return;
            foreach (var f in joined)
                f.Progress = value;
            Notify(job);
        });

        try
        {
            await write(output, progress);
            SizeLimit.Check(job.Preset, [output], joined.Select(f => f.SourcePath)); // joined media aren't fitted: one over the limit is refused (#553)
            if (SizeLimit.IsUnderMinimum(job.Preset, [output]))
                first.UnderMinimumSize = true;
            first.Outputs.Add(output);
            foreach (var f in joined)
            {
                f.State = FileState.Done;
                f.Progress = 1;
            }
        }
        catch (OperationCanceledException)
        {
            allocator.Discard();
            foreach (var f in joined)
                f.State = FileState.Cancelled;
        }
        catch (ConversionRefusedException ex)
        {
            allocator.Discard();
            _log.LogInformation("Joining {Count} file(s) into {Output} was refused: {Reason}", inputCount, output, ex.Message);
            foreach (var f in joined)
                FailFile(job, f, ex.ErrorKey, ex.Detail);
        }
        catch (Exception ex)
        {
            allocator.Discard();
            _log.LogWarning(ex, "Joining {Count} file(s) into {Output} failed", inputCount, output);
            foreach (var f in joined)
                FailFile(job, f, "error.conversion_failed", ex.Message);
        }
        Notify(job);
    }

    private void FailFile(ConversionJob job, FileResult file, string key, string? detail)
    {
        file.State = FileState.Failed;
        file.ErrorKey = key;
        file.ErrorDetail = detail;
        file.Progress = 1;
        Notify(job);
    }

    /// <summary>
    /// Why a file the preset turns, mirrors, covers parts of, draws on, sets on a background or puts a watermark on
    /// can't be: no step of its route changes images.
    /// </summary>
    private static string CannotReworkKey(ImageOptions image) =>
        image.HidesAreas ? "error.cannot_hide"
        : image.HasAnnotations || image.AddsBackdrop || image.HasWatermark ? "error.images_only"
        : "error.cannot_turn";

    /// <summary>
    /// A file that would be used as it is although the preset turns, mirrors, covers parts of, draws on or sets it on a
    /// background.
    /// </summary>
    private void FailUnturned(ConversionJob job, FileResult file, string detail)
    {
        file.State = FileState.Failed;
        file.ErrorKey = CannotReworkKey(job.Preset.Image);
        file.ErrorDetail = detail;
        file.Progress = 1;
        Notify(job);
    }

    /// <summary>Packs every source file, unchanged, into one archive named after the first file.</summary>
    private async Task RunCombinedAsync(ConversionJob job, string workDir)
    {
        var format = FormatRegistry.Get(job.Preset.TargetFormat);
        var inputs = new List<FileResult>();
        foreach (var file in job.Files.Where(f => !Stopped(f)))
        {
            // Folders are packed with their content.
            if (File.Exists(file.SourcePath) || Directory.Exists(file.SourcePath))
                inputs.Add(file);
            else
                MarkFailed(file, "The file no longer exists.");
        }
        if (inputs.Count == 0)
        {
            Notify(job);
            return;
        }

        var allocator = CreateFinalAllocator(job, inputs[0].SourcePath, 1, oneFile: true);
        var output = allocator.Allocate(format.PrimaryExtension);
        if (output is null)
        {
            foreach (var f in inputs)
            {
                f.State = FileState.Skipped;
                f.Progress = 1;
            }
            Notify(job);
            return;
        }

        foreach (var f in inputs)
            f.State = FileState.Running;
        Notify(job);
        var progress = new Progress<double>(p =>
        {
            // Reports arrive on the thread pool, possibly out of order: progress only moves forward.
            var value = Math.Clamp(p, 0, 1);
            if (value <= inputs[0].Progress)
                return;
            foreach (var f in inputs)
                f.Progress = value;
            Notify(job);
        });

        try
        {
            // A Shapefile goes into the archive with its companion files (.shx, .dbf, .prj, ...): the .shp alone is no map.
            // So does a VobSub .idx with its .sub.
            var files = new List<string>();
            var packed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var source in inputs.Select(f => f.SourcePath))
            {
                foreach (var file in new[] { source }.Concat(CompanionFiles.Of(source)))
                {
                    if (packed.Add(Path.GetFullPath(file)))
                        files.Add(file);
                }
            }
            // An archive with a file from the internet in it still came from there, whichever file that was.
            var mark = Platform.MarkOfTheWeb.ReadFirst(files, _log, job.CancellationToken);
            await _combiner!.CombineAsync(files, output, format.Id, job.Preset, workDir, progress, job.CancellationToken);
            if (mark is not null && File.Exists(output))
                Platform.MarkOfTheWeb.TryWrite(output, mark, _log);
            inputs[0].Outputs.Add(output);
            foreach (var f in inputs)
            {
                f.State = FileState.Done;
                f.Progress = 1;
            }
        }
        catch (OperationCanceledException)
        {
            allocator.Discard();
            foreach (var f in inputs)
                f.State = FileState.Cancelled;
        }
        catch (Exception ex)
        {
            allocator.Discard();
            _log.LogWarning(ex, "Packing {Count} file(s) into {Output} failed", inputs.Count, output);
            foreach (var f in inputs)
                MarkFailed(f, ex.Message);
        }
        Notify(job);

        static void MarkFailed(FileResult f, string detail)
        {
            f.State = FileState.Failed;
            f.ErrorKey = "error.conversion_failed";
            f.ErrorDetail = detail;
            f.Progress = 1;
        }
    }

    /// <summary>A file (not a folder) with nothing in it. Combining still packs such a file as it is.</summary>
    private static bool IsEmptyFile(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists && info.Length == 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    /// <summary>The creation and modification dates of <paramref name="source"/>, or null when they can't be read.</summary>
    private static (DateTime Created, DateTime Modified)? DatesOf(string source)
    {
        try
        {
            return (File.GetCreationTimeUtc(source), File.GetLastWriteTimeUtc(source));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Gives the outputs the creation and modification dates of the source (<see cref="OutputRule.KeepDates"/>).</summary>
    private void CopyDates((DateTime Created, DateTime Modified) dates, IEnumerable<string> outputs)
    {
        try
        {
            var (created, modified) = dates;
            foreach (var output in outputs)
            {
                if (File.Exists(output))
                {
                    File.SetCreationTimeUtc(output, created);
                    File.SetLastWriteTimeUtc(output, modified);
                }
                else if (Directory.Exists(output))
                {
                    Directory.SetCreationTimeUtc(output, created);
                    Directory.SetLastWriteTimeUtc(output, modified);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The conversion itself worked: keep the files, only the dates are new.
            _log.LogWarning(ex, "Could not copy the source's dates to {Outputs}", string.Join(", ", outputs));
        }
    }

    /// <summary>
    /// Converts one source file along its planned route.
    /// With <paramref name="finalOutput"/> false, results stay in the work directory as <paramref name="intermediate"/>
    /// files (PDF for merging, TIFF pages for a multi-page TIFF). <paramref name="ceiling"/> is the file's progress once
    /// the route is done (a slideshow's pictures leave the rest to the video). <paramref name="options"/> is the preset
    /// the route runs with, the job's unless given (the pictures of a merge become plain PNGs first).
    /// </summary>
    private async Task<IReadOnlyList<string>> RunFileAsync(
        ConversionJob job, FileResult file, int index, RoutePlanner planner, string workDir, bool finalOutput,
        string intermediate = "pdf", double ceiling = 1, Preset? options = null, RecoveryRun? recovery = null)
    {
        var ct = job.CancellationToken;
        var runWith = options ?? job.Preset;
        if (Stopped(file))
            return [];
        var source = file.IsFolder ? FormatRegistry.FindById(FormatRegistry.Folder) : FormatRegistry.Detect(file.SourcePath);
        if (source is null)
            return Fail(file, "error.unsupported_source", "." + FormatRegistry.ExtensionOf(file.SourcePath));
        // A file just made with "New" in the file manager stays 0 bytes until its app saves it: no engine can read it,
        // and their errors ("Central Directory corrupt") don't say why.
        if (IsEmptyFile(file.SourcePath))
            return Fail(file, "error.empty_file", null);

        // An envelope (a signed .p7m) is converted as the file inside it: the route opens it first, and everything
        // below that depends on the format (same format, frames, OCR, …) asks about the file inside.
        var from = source;
        var opener = _catalog.All.OfType<IEnvelopeOpener>().FirstOrDefault(o => o.Opens(source.Id));
        if (opener is not null)
        {
            try
            {
                from = FormatRegistry.Get(opener.InnerFormat(file.SourcePath, source.Id));
            }
            catch (ConversionRefusedException ex)
            {
                _log.LogInformation("Opening {File} was refused: {Reason}", file.SourcePath, ex.Message);
                return Fail(file, ex.ErrorKey, ex.Detail);
            }
        }

        var target = !finalOutput ? intermediate
            : runWith.TargetFormat == BuiltInData.SameAsSource ? runWith.CropsVideo ? VideoCrop.TargetFor(from.Id) : from.Id
            : runWith.TargetFormat;

        // "Same format as the audio" (#1490): the format that holds the video's sound as it is, read from the file.
        if (target == BuiltInData.SameAsAudio)
        {
            var reader = _catalog.All.OfType<IAudioCopyTarget>().FirstOrDefault();
            if (from.Category != FormatCategory.Video || reader is null || reader is IConverter { } engine && !engine.GetStatus().IsAvailable)
                return Fail(file, "error.no_route", $"{from.Id} → mka", new RouteRequest(from.Id, "mka"));
            try
            {
                target = await reader.AudioCopyTargetAsync(file.SourcePath, ct);
            }
            catch (OperationCanceledException)
            {
                file.State = FileState.Cancelled;
                Notify(job);
                return [];
            }
            catch (ConversionRefusedException ex)
            {
                return Fail(file, ex.ErrorKey, ex.Detail);
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "Reading the sound of {File} failed", file.SourcePath);
                return Fail(file, "error.conversion_failed", ex.Message);
            }
        }

        // "Save every frame": a video becomes a folder of pictures in one step of its own; "Extract Live/Motion Photo
        // video" likewise takes a photo's video, and "Live / Motion Photo" makes one of a video. Never for an
        // intermediate file, and never on the way to another format (video → JPG is otherwise one still frame, photo →
        // MP4 a video of the still picture).
        var frames = finalOutput && runWith.SavesFramesOf(from.Id);
        var motionPhoto = finalOutput && runWith.ExtractsMotionOf(from.Id);
        var livePhoto = finalOutput && runWith.MakesLivePhotoOf(from.Id);
        var caption = finalOutput && runWith.CaptionsVideo(from.Id);
        // Captions, then translated (#1743): the translator's step comes after Whisper's in the same route.
        var captionTranslate = caption && runWith.Media.TranslateCaptions;
        var translate = finalOutput && runWith.Translate.Enabled;
        if (translate && !runWith.TranslatesDocument(from.Id))
            return Fail(file, "error.no_route", $"{from.Id} → {target}", new RouteRequest(from.Id, target, Translate: true));
        var upscale = finalOutput && runWith.Upscale.Enabled;
        if (upscale && !UpscaleTool.CanUpscale(from.Id))
            return Fail(file, "error.no_route", $"{from.Id} → {target}", new RouteRequest(from.Id, target, Upscale: true));
        // "Recognize text": Tesseract writes a searchable PDF first, read on into DOCX, TXT, … from there. Also for the
        // PDFs that are merged into one.
        var ocr = (finalOutput || target == "pdf") && runWith.RecognizesTextOf(from.Id);
        // "Clean scan" (#1512): the page is cleaned into a picture first and the text recognized on that, a JPEG for colour
        // and grey, a 1-bit PNG for black and white.
        var cleanScan = runWith.Image.CleanScan;
        var ocrThrough = !ocr || cleanScan == CleanScanMode.Off || FormatRegistry.FindById(from.Id)?.Category != FormatCategory.Image ? null
            : cleanScan == CleanScanMode.BlackAndWhite ? "png" : "jpg";
        // "Metadata": only an engine that writes the metadata and nothing else, never a route that re-encodes the file.
        // An envelope has no such edge: opening it for the file inside would drop the changes without a word.
        var metadata = finalOutput && runWith.EditsMetadata;
        var cover = finalOutput && runWith.EditsCover;
        // An envelope whose inner video is already the target format (e.g. an fMP4 .m3u8 playlist → MP4) still needs
        // FFmpeg after opening when media options ask to compress, scale, crop, strip metadata, or otherwise re-encode.
        var reprocess = finalOutput && opener is not null && from.Id == target
            && from.Category == FormatCategory.Video && runWith.Media.ReprocessesVideo(target);
        // An electronic invoice becomes a page on its way to a document; other XML stays data (#2555).
        var invoice = opener is null && _catalog.All.OfType<IInvoiceCheck>().Any(c => c.IsInvoice(file.SourcePath, source.Id));
        var route = opener is null || metadata || cover
            ? planner.Plan(source.Id, target, frames, motionPhoto: motionPhoto, livePhoto: livePhoto, ocr: ocr, caption: caption, translate: translate || captionTranslate,
                metadata: metadata, upscale: upscale, ocrThrough: ocrThrough, invoice: invoice, cover: cover)
            : planner.PlanThrough(source.Id, from.Id, target, frames, motionPhoto: motionPhoto, livePhoto: livePhoto, ocr: ocr, caption: caption, translate: translate || captionTranslate,
                upscale: upscale, reprocess: reprocess);
        // No translator in the planner (Ollama not running): the captions are still written, untranslated, with a note.
        var captionsUntranslated = false;
        if (route is null && captionTranslate && !translate)
        {
            route = opener is null || metadata
                ? planner.Plan(source.Id, target, frames, motionPhoto: motionPhoto, livePhoto: livePhoto, ocr: ocr, caption: caption,
                    metadata: metadata, upscale: upscale)
                : planner.PlanThrough(source.Id, from.Id, target, frames, motionPhoto: motionPhoto, livePhoto: livePhoto, ocr: ocr, caption: caption,
                    upscale: upscale, reprocess: reprocess);
            captionsUntranslated = route is not null;
        }
        // A clean scan without Tesseract is still made, without its text (#1512).
        var scanWithoutText = false;
        if (route is null && ocrThrough is not null && opener is null)
        {
            ocr = false;
            route = planner.Plan(source.Id, target, frames, motionPhoto: motionPhoto, livePhoto: livePhoto, caption: caption, translate: translate || captionTranslate,
                metadata: metadata, upscale: upscale);
            scanWithoutText = route is not null;
        }
        if (route is null)
            return Fail(file, "error.no_route", $"{from.Id} → {target}",
                new RouteRequest(from.Id, target, Frames: frames, MotionPhoto: motionPhoto, LivePhoto: livePhoto, Ocr: ocr,
                    Translate: translate || captionTranslate, Metadata: metadata, Upscale: upscale));

        // A step that draws text without shaping (rhwp) would break Arabic, Hebrew, Indic or Thai text: such a file
        // takes a route without it (LibreOffice), or is refused with the reason rather than written broken. One
        // scan of the file's text answers this and the widths question below. Not for an envelope, whose own bytes
        // aren't the document's.
        var scripts = opener is null && route.Steps.FirstOrDefault(s => s.Unshaped)?.Converter is ITextShapingCheck check
            ? ScanScripts(check, file.SourcePath, source.Id)
            : null;
        if (scripts?.NeedsShaping is { } script)
        {
            _log.LogInformation("{File} has {Script} text, which {Engine} can't draw: planning a route without it",
                file.SourcePath, script, route.Steps.First(s => s.Unshaped).Converter.DisplayName);
            route = planner.Plan(source.Id, target, frames, shaping: true, ocr: ocr, invoice: invoice);
            if (route is null)
                return Fail(file, "error.needs_shaping", script);
        }
        // Letters the engine has no widths for — anything outside ASCII and Latin-1 but the full-width CJK it
        // estimates at an em (Polish, Turkish, Vietnamese, Greek, Cyrillic, ... — rhwp#8143) — overlap at a fixed
        // half-em: still readable, so the file is never refused, it only takes a route without the unshaped step
        // when there is one.
        else if (scripts?.WithoutWidths is { } unmeasured)
        {
            _log.LogInformation("{File} has {Script} text, which {Engine} can't measure: planning a route without it",
                file.SourcePath, unmeasured, route.Steps.First(s => s.Unshaped).Converter.DisplayName);
            route = planner.Plan(source.Id, target, frames, shaping: true, invoice: invoice) ?? route;
        }

        // Rotate / flip: only an engine that turns images does it. Without one the file would come out unturned
        // (a PDF or a video re-encoded "as rotated"); with two in the route (EPS → PNG → JPG) it would turn twice.
        // Parts of a picture to hide likewise, once: a route that can't cover them must not write the picture uncovered.
        // "Clean scan" likewise once (#1512): its level run twice would crush the page; a route without such a step
        // simply doesn't clean.
        var turnAt = runWith.Image.ReworksPixels || runWith.Image.CleanScan != CleanScanMode.Off ? route.FirstTransformStep() : -1;
        if (runWith.Image.ReworksPixels && turnAt < 0)
            return Fail(file, CannotReworkKey(runWith.Image), $"{source.Id} → {target}");
        var unturned = turnAt < 0 ? runWith : Unturned(runWith);

        file.State = FileState.Running;
        Notify(job);
        // A file saved from a browser first has part of its progress already.
        var floor = file.Progress;
        ceiling = Math.Max(ceiling, floor);
        // The last step's allocator: how many paths it handed out tells a single output from several, and what a
        // failed or cancelled conversion started there is undone through it.
        FinalAllocator? final = null;

        try
        {
            IReadOnlyList<string> inputs = [file.SourcePath];
            // What a size limit in percent is of: the source, but for a playlist its joined segments.
            var sized = file.SourcePath;
            // "Save as ZIP": the last step writes into the work folder and the files are packed into one ZIP afterwards.
            var zipResult = finalOutput && runWith.Output.ZipResult;
            // Captions, then translated (#1743): Whisper's own files, kept when the translation can't run or when
            // "Keep the original subtitles" asks for them.
            IReadOnlyList<string>? captionOutputs = null;
            var untranslated = captionsUntranslated;
            if (untranslated)
                file.NoticeKey = "notice.captions_not_translated";
            if (scanWithoutText)
                file.NoticeKey = "notice.scan_without_text";
            for (var s = 0; s < route.Steps.Count; s++)
            {
                var step = route.Steps[s];
                var isLast = s == route.Steps.Count - 1;
                IOutputAllocator plainAllocator = isLast && finalOutput && !zipResult
                    ? final = CreateFinalAllocator(job, file.SourcePath, index, recovery: recovery)
                    : new TempAllocator(workDir, file.IsFolder ? Path.GetFileName(Path.TrimEndingDirectorySeparator(file.SourcePath)) : FormatRegistry.NameWithoutExtension(file.SourcePath));
                var translatesCaptions = step.Translate && s > 0 && route.Steps[s - 1].Caption;
                // Translated captions are "{name}.{lang}.srt" unless the preset names its files itself; with the
                // original kept too they always are, so the two never take the same name.
                // Only a known language code goes into the name: a hand-edited preset can't add "../" or a slash.
                var allocator = translatesCaptions && (runWith.Output.FileNamePattern == "{name}" || runWith.Media.KeepOriginalCaptions)
                    && WhisperLanguages.All.Any(l => l.Code == runWith.Translate.TargetLanguage)
                    ? new SuffixAllocator(plainAllocator, "." + runWith.Translate.TargetLanguage)
                    : plainAllocator;

                var outputs = new List<string>();
                foreach (var input in inputs)
                {
                    ct.ThrowIfCancellationRequested();
                    var stepIndex = s;
                    var progress = new Progress<double>(p =>
                    {
                        // Reports arrive on the thread pool, possibly out of order: progress only moves forward.
                        var value = floor + (ceiling - floor) * (stepIndex + Math.Clamp(p, 0, 1)) / route.Steps.Count;
                        if (value <= file.Progress)
                            return;
                        file.Progress = value;
                        Notify(job);
                    });

                    // An encrypted archive (#1791): the password is asked for with the engine free, so the batch's other files
                    // don't wait behind the window, and the step runs again with it. A wrong one is asked for again.
                    var password = job.ArchivePassword;
                    if (await TryConvertAsync(password) is { } locked)
                    {
                        // One archive of the job at a time from here, the retry included: the files running beside it wait
                        // and then try the password that worked, instead of all asking at once.
                        await job.ArchivePasswordGate.WaitAsync(ct);
                        try
                        {
                            var typed = false;
                            while (locked is not null)
                            {
                                if (job.ArchivePassword is { } known && known != password)
                                {
                                    password = known; // found by another archive of the job meanwhile
                                    typed = false;
                                }
                                else
                                {
                                    var answer = await job.AskArchivePassword!(
                                        new ArchivePasswordRequest(file.SourcePath, typed && locked.WrongPassword), ct);
                                    // Cancelled while the window was open: the file is cancelled, not "password-protected".
                                    ct.ThrowIfCancellationRequested();
                                    if (string.IsNullOrEmpty(answer))
                                        throw locked;
                                    password = new ArchivePassword(answer);
                                    typed = true;
                                }
                                locked = await TryConvertAsync(password);
                            }
                            // The next encrypted archive of this job tries it first.
                            job.ArchivePassword = password;
                        }
                        finally
                        {
                            job.ArchivePasswordGate.Release();
                        }
                    }

                    // Null when converted, also when captions were kept untranslated; the password error when one
                    // can be asked for.
                    async Task<ArchivePasswordException?> TryConvertAsync(ArchivePassword? given)
                    {
                        try
                        {
                            outputs.AddRange(await ConvertOnceAsync(given));
                            return null;
                        }
                        catch (ArchivePasswordException ex) when (job.AskArchivePassword is not null)
                        {
                            // The folder name the failed try took is free again: the retry unpacks into "name", not
                            // "name (2)", and isn't skipped as taken.
                            final?.Release(except: outputs);
                            return ex;
                        }
                        catch (ConversionRefusedException ex) when (translatesCaptions && CaptionTranslationUnavailable(ex.ErrorKey))
                        {
                            // No local AI to translate with: the transcription isn't lost, its subtitles are saved
                            // untranslated and the file says why.
                            _log.LogInformation("Captions of {File} kept untranslated: {Reason}", file.SourcePath, ex.Message);
                            if (plainAllocator.Allocate(FormatRegistry.FindById(step.To)?.PrimaryExtension ?? step.To) is { } kept)
                            {
                                File.Copy(input, kept, overwrite: true);
                                outputs.Add(kept);
                            }
                            file.NoticeKey = "notice.captions_not_translated";
                            untranslated = true;
                            return null;
                        }
                    }

                    async Task<IReadOnlyList<string>> ConvertOnceAsync(ArchivePassword? given)
                    {
                        IDisposable? memoryLease = null;
                        SemaphoreSlim? engineGate = null;
                        if (_imageMemoryGate is not null && string.Equals(step.Converter.Id, MagickConverterId, StringComparison.Ordinal))
                        {
                            var estimated = _imageMemoryGate.NeedsEstimate && step.Converter is IMemoryEstimator estimator
                                ? estimator.EstimateBytes(input, step.From, step.To)
                                : 0;
                            memoryLease = await _imageMemoryGate.AcquireAsync(estimated, info =>
                            {
                                if (Interlocked.Exchange(ref job.MemoryWaitLogged, 1) == 0)
                                {
                                    _log.LogInformation(
                                        "Waiting for free memory before starting the next ImageMagick conversion in job {Job} " +
                                        "({AvailableMb} MB free of {TotalMb} MB, need {NeededMb} MB, {Active} running)",
                                        job.Id, info.AvailableBytes / Megabyte, info.TotalBytes / Megabyte,
                                        info.NeededBytes / Megabyte, info.ActiveCount);
                                }
                            }, ct);
                        }
                        else
                        {
                            engineGate = GateFor(step.Converter);
                            await engineGate.WaitAsync(ct);
                        }
                        try
                        {
                            // Turned (and covered) once, in step turnAt: every other step gets the preset without rotation,
                            // flip and hidden parts, also one before it whose engine applies image options but doesn't say
                            // it turns.
                            var preset = s == turnAt ? runWith : unturned;
                            // Playback speed changes once, in the step that writes the output: an animation passed from one
                            // engine to another would otherwise change speed in both.
                            if (preset.Image.ChangesSpeed && !(isLast && finalOutput))
                                preset = AtOriginalSpeed(preset);
                            // Likewise the size limit: only the result has to fit, not a picture passed to the next engine.
                            if ((preset.Image.MaxSizeMb > 0 || preset.Image.MinSizeMb > 0 || preset.Media.MaxSizeMb > 0 || preset.Media.MaxSizePercent > 0) && !(isLast && finalOutput))
                                preset = WithoutSizeLimit(preset);
                            var stepInfo = new ConversionStep(input, step.From, step.To, preset, allocator, workDir, step.FrameSequence,
                                key => file.NoticeKey = key, step.MotionPhoto, step.LivePhoto, fonts =>
                                {
                                    // Replace the collection as one value: the UI can enumerate its snapshot while this
                                    // worker reports another step without racing a mutable List.
                                    file.MissingFonts = file.MissingFonts.Concat(fonts)
                                        .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                                    Notify(job);
                                }, file.SourcePath, Caption: step.Caption, Translate: step.Translate,
                                CountedNotice: (key, counts) =>
                                {
                                    file.NoticeKey = key;
                                    file.NoticeCounts = new CountedNotice(key, counts);
                                })
                            {
                                NextConverterId = isLast ? null : route.Steps[s + 1].Converter.Id,
                                ForJoining = !finalOutput,
                            };
                            return await step.Converter.ConvertAsync(stepInfo with { ArchivePassword = given }, progress, ct);
                        }
                        finally
                        {
                            memoryLease?.Dispose();
                            engineGate?.Release();
                        }
                    }
                }
                inputs = outputs;
                if (s == 0 && source.Id == "m3u8" && outputs.Count == 1)
                    sized = outputs[0];
                if (step.Caption)
                    captionOutputs = outputs;
            }

            // "Keep the original subtitles": Whisper's own files go next to the translated ones.
            if (finalOutput && runWith.Media.KeepOriginalCaptions && !untranslated && route.Steps[^1].Translate && captionOutputs is { Count: > 0 })
                inputs = [.. KeepOriginalCaptions(captionOutputs, zipResult ? null : final), .. inputs];

            // Under "Save as ZIP" the output is still in the work folder: the source copied over it goes into the ZIP.
            // Never with hidden parts or a watermark (KeepsSmallerOriginal), nor for an envelope, which isn't a file of
            // the result's format.
            var copiedSource = finalOutput && runWith.KeepsSmallerOriginal
                && opener is null && inputs.Count == 1
                && CopyIfNotSmaller(file.SourcePath, inputs[0]);
            if (copiedSource)
                file.NoticeKey = "notice.pdf_not_smaller";
            // Watermark, page numbers, header, footer, password, then PDF/A: on every PDF this file became, from whichever engine.
            if (finalOutput && runWith.TargetFormat == "pdf")
            {
                await FinishPdfsAsync(runWith, inputs, file.SourcePath, ct);
                await ArchivePdfsAsync(runWith, inputs, file, workDir, changed: runWith.Pdf.FinishesPdf, ct);
            }
            // The size limit (#553): a result the engine couldn't fit (HEIC, a render, an animation) isn't handed over.
            if (finalOutput)
                SizeLimit.Check(runWith, inputs, sized);
            // The minimum (#662), on the pictures themselves: after the source was copied over, before they go into a ZIP.
            if (finalOutput && SizeLimit.IsUnderMinimum(runWith, inputs))
                file.UnderMinimumSize = true;

            if (zipResult && inputs.Count > 0)
                inputs = PackZip(job, file, index, inputs, ct);
            // One output, and nothing else handed out for it (a Markdown file's picture folder goes with it).
            else if (finalOutput && inputs.Count == 1 && final is { Handed: 1, StagesOutputs: false })
                inputs = [NextToSource(job, file, index, inputs[0], final)];

            // The source's dates and Mark of the Web are read now: "Replace the original" may send it to the Trash below.
            // "Shift dates" gives the file's dates on disk its new date taken, over "Keep dates" (#2094).
            var dates = !finalOutput ? null
                : runWith.Metadata?.FileDateOf(file.SourcePath) is { } shifted ? (shifted, shifted)
                : runWith.Output.KeepDates ? DatesOf(file.SourcePath) : null;
            // A file converted from one that came from the internet still did (Office's macro block, SmartScreen).
            var mark = finalOutput ? Platform.MarkOfTheWeb.Read(file.SourcePath) : null;
            if (finalOutput && !zipResult && inputs.Count == 1)
                inputs = [ReplaceOriginal(job, file, source.Id, inputs[0], copiedSource)];
            if (finalOutput && !zipResult && !copiedSource)
                TrashOriginal(job, file, source.Id, inputs);

            if (finalOutput)
            {
                // The mark first: writing its stream sets the file's modified date on NTFS.
                if (mark is not null)
                    foreach (var output in inputs.Where(File.Exists))
                        Platform.MarkOfTheWeb.TryWrite(output, mark, _log);
                if (dates is { } kept)
                    CopyDates(kept, inputs);
                if (final is { StagesOutputs: true })
                    inputs = await final.PublishAsync(inputs, ct);
            }
            // A name the engine took but wrote nothing to is free again.
            final?.Release(except: inputs);
            if (finalOutput)
                file.Outputs.AddRange(inputs);
            file.State = inputs.Count == 0 && finalOutput ? FileState.Skipped : FileState.Done;
            file.Progress = ceiling;
            Notify(job);
            return inputs;
        }
        catch (OperationCanceledException)
        {
            final?.Discard();
            file.State = FileState.Cancelled;
            Notify(job);
            return [];
        }
        catch (ConversionRefusedException ex)
        {
            final?.Discard();
            _log.LogInformation("Converting {File} was refused: {Reason}", file.SourcePath, ex.Message);
            return Fail(file, ex.ErrorKey, ex.Detail);
        }
        catch (Exception ex)
        {
            final?.Discard();
            _log.LogWarning(ex, "Converting {File} failed", file.SourcePath);
            return Fail(file, "error.conversion_failed", ex.Message);
        }

        static Preset Unturned(Preset preset)
        {
            var copy = preset.Clone();
            copy.Image.Rotation = ImageRotation.None;
            copy.Image.Flip = ImageFlip.None;
            copy.Image.HiddenAreas = null;
            copy.Image.Annotations = null;
            copy.Image.Backdrop = null;
            copy.Image.Watermark = null;
            copy.Image.Frame = null;
            copy.Image.FrameCaption = null;
            copy.Image.FrameVideo = null;
            copy.Image.CleanScan = CleanScanMode.Off;
            return copy;
        }

        static Preset AtOriginalSpeed(Preset preset)
        {
            var copy = preset.Clone();
            copy.Image.AnimationSpeed = 1;
            return copy;
        }

        static Preset WithoutSizeLimit(Preset preset)
        {
            var copy = preset.Clone();
            copy.Image.MaxSizeMb = 0;
            copy.Image.MinSizeMb = 0;
            copy.Media.MaxSizeMb = 0;
            copy.Media.MaxSizePercent = 0;
            return copy;
        }

        IReadOnlyList<string> Fail(FileResult f, string key, string? detail, RouteRequest? failedRoute = null)
        {
            f.State = FileState.Failed;
            f.ErrorKey = key;
            f.ErrorDetail = detail;
            f.FailedRoute = failedRoute;
            f.Progress = 1;
            Notify(job);
            return [];
        }
    }

    /// <summary>The translator can't run here (no local AI server, or no model in it): captions are then kept untranslated.</summary>
    private static bool CaptionTranslationUnavailable(string errorKey) =>
        errorKey is "error.translation_needs_engine" or "engines.package.translator.no_model"
        or "error.translation_needs_server" or "error.ai_server_no_model" // the same with an OpenAI-compatible server (#1722)
        or "error.ai_server_timeout"; // a model too slow for the time set (#2222)

    /// <summary>
    /// Whisper's untranslated captions as results: copied to names of the output rule, or, for a ZIP
    /// (<paramref name="final"/> null), the work files themselves, which go into it.
    /// </summary>
    private static IReadOnlyList<string> KeepOriginalCaptions(IReadOnlyList<string> captions, FinalAllocator? final)
    {
        if (final is null)
            return captions;
        var kept = new List<string>();
        foreach (var caption in captions)
        {
            if (final.Allocate(Path.GetExtension(caption).TrimStart('.')) is not { } path)
                continue;
            File.Copy(caption, path, overwrite: true);
            kept.Add(path);
        }
        return kept;
    }

    /// <summary>Hands out the names of <paramref name="inner"/> with <paramref name="suffix"/> added, e.g. "clip.ar.srt".</summary>
    private sealed class SuffixAllocator(IOutputAllocator inner, string suffix) : IOutputAllocator
    {
        public string? Allocate(string extension, string? more = null) => inner.Allocate(extension, suffix + more);
    }

    /// <summary>
    /// Packs the files one source was converted to into one ZIP (named by the preset's output rule, so the conflict
    /// policy applies to it) and returns it; empty when the rule says to skip an existing ZIP. Files keep their names
    /// inside, a clash gets "name (2).ext", and a ZIP that can't be completed is deleted.
    /// </summary>
    private IReadOnlyList<string> PackZip(ConversionJob job, FileResult file, int index, IReadOnlyList<string> files, CancellationToken ct)
    {
        var allocator = CreateFinalAllocator(job, file.SourcePath, index, oneFile: true);
        if (allocator.Allocate("zip") is not { } zipPath)
            return [];
        try
        {
            using (var stream = new FileStream(zipPath, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16))
            using (var archive = new System.IO.Compression.ZipArchive(stream, System.IO.Compression.ZipArchiveMode.Create))
            {
                var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var path in files)
                {
                    ct.ThrowIfCancellationRequested();
                    var name = Path.GetFileName(path);
                    for (var n = 2; !used.Add(name); n++)
                        name = $"{Path.GetFileNameWithoutExtension(path)} ({n}){Path.GetExtension(path)}";
                    System.IO.Compression.ZipFileExtensions.CreateEntryFromFile(archive, path, name, System.IO.Compression.CompressionLevel.Optimal);
                }
            }
        }
        catch
        {
            try
            {
                File.Delete(zipPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            allocator.Discard();
            throw;
        }
        return [zipPath];
    }

    /// <summary>
    /// Puts the source in place of <paramref name="output"/> when both have the same format and the output is not
    /// smaller (<see cref="OutputRule.OnlyIfSmaller"/>). True when it did.
    /// </summary>
    private static bool CopyIfNotSmaller(string source, string output)
    {
        if (!string.Equals(FormatRegistry.Detect(source)?.Id, FormatRegistry.Detect(output)?.Id, StringComparison.Ordinal)
            || !File.Exists(output) || new FileInfo(output).Length < new FileInfo(source).Length)
            return false;
        File.Copy(source, output, overwrite: true);
        return true;
    }

    /// <summary>The engine's scan; one that fails (an unreadable file) finds nothing, and the conversion reports the file.</summary>
    private TextScripts? ScanScripts(ITextShapingCheck check, string path, string format)
    {
        try
        {
            return check.ScanScripts(path, format);
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Could not check the scripts of {File}", path);
            return null;
        }
    }

    private SemaphoreSlim GateFor(IConverter converter) =>
        _engineGates.GetOrAdd(converter.Id, _ =>
        {
            var max = converter.MaxParallelism <= 0 ? Environment.ProcessorCount : converter.MaxParallelism;
            return new SemaphoreSlim(max, max);
        });

    /// <param name="oneFile">The output is one file whatever happens (a merged PDF, a multi-page TIFF, an archive).</param>
    private FinalAllocator CreateFinalAllocator(ConversionJob job, string sourcePath, int index, bool oneFile = false, RecoveryRun? recovery = null) =>
        new(this, oneFile ? ForOneFile(job.Preset.Output) : job.Preset.Output,
            new OutputPathResolver.Tokens(sourcePath, job.PresetDisplayName, index, job.CreatedAt,
                recovery is null && job.Files.Any(f => f.IsFolder && FileSystemPaths.Comparer.Equals(f.SourcePath, sourcePath))),
            recovery, index - 1);

    /// <summary>The rule for a single output file (<see cref="OutputRule.ForOneFile"/>).</summary>
    private static OutputRule ForOneFile(OutputRule rule) => rule.ForOneFile();

    /// <summary>
    /// With <see cref="OutputRule.SubfolderOnlyForSeveralFiles"/>: moves the one file a source became out of the
    /// subfolder to the folder next to the source, keeping its name (the conflict policy applies there), and removes
    /// the subfolder if that left it empty. A file that can't be moved (the policy skips an existing file, or the file
    /// is in use) stays in the subfolder.
    /// </summary>
    private string NextToSource(ConversionJob job, FileResult file, int index, string output, FinalAllocator allocator)
    {
        var rule = ForOneFile(job.Preset.Output);
        if (ReferenceEquals(rule, job.Preset.Output) || !File.Exists(output)
            // Pandoc writes a document's pictures into "<name>_files" beside it, outside the allocator: they stay together.
            || Directory.Exists(Path.Combine(Path.GetDirectoryName(output)!, Path.GetFileNameWithoutExtension(output) + "_files")))
            return output;
        // The name was already made from the pattern and renames: it is kept as it is.
        rule.FileNamePattern = Path.GetFileNameWithoutExtension(output);
        rule.Renames = [];

        lock (_reservedOutputs)
        {
            var tokens = new OutputPathResolver.Tokens(file.SourcePath, job.PresetDisplayName, index, job.CreatedAt, file.IsFolder);
            var target = OutputPathResolver.Resolve(rule, tokens, Path.GetExtension(output),
                p => !PathsEqual(p, output) && (File.Exists(p) || Directory.Exists(p) || _reservedOutputs.ContainsKey(p)));
            if (target is null || PathsEqual(target, output))
                return output;
            try
            {
                // Over an existing file only when the policy says so: one that appeared since is never replaced.
                File.Move(output, target, overwrite: rule.Conflict == ConflictPolicy.Overwrite);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _log.LogWarning(ex, "Could not move {Output} next to its source", output);
                return output;
            }
            allocator.Moved(output, target);
            // Another file of this or a running job may still be written into the same subfolder: RemoveIfEmpty waits.
            RemoveIfEmpty(Path.GetDirectoryName(output)!);
            return target;
        }

        static bool PathsEqual(string a, string b) =>
            string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), Platform.FileSystemPaths.Comparison);
    }

    /// <summary>How many conversions hold an output path, and whether more than one ever did.</summary>
    private sealed class Reservation
    {
        public int Holders = 1;

        /// <summary>
        /// Handed to a second conversion too: "Overwrite" gives two files that become the same name the same path. Then
        /// neither may delete it when it fails: the other one's finished file may be there.
        /// </summary>
        public bool Shared;
    }

    /// <summary>Takes <paramref name="path"/> (under the lock); true if nobody held it.</summary>
    private bool Reserve(string path)
    {
        if (_reservedOutputs.TryGetValue(path, out var reservation))
        {
            reservation.Holders++;
            reservation.Shared = true;
            return false;
        }
        _reservedOutputs[path] = new Reservation();
        return true;
    }

    /// <summary>
    /// "Replace the original" (<see cref="OutputRule.ReplaceOriginal"/>): the finished <paramref name="output"/> takes the
    /// source's place and the source goes to the Recycle Bin / Trash. The path of the result is returned. The result is
    /// first moved next to the source under a temporary name (a copy when it was saved on another drive), so a failure
    /// there leaves the source alone; then the source goes to the Trash; then the result is renamed within the folder.
    /// Anything that stops it keeps the source, with a note saying why.
    /// </summary>
    /// <param name="copiedSource">"Only if smaller" copied the source as the result: nothing changed, so the source stays
    /// where it is and the copy goes.</param>
    private string ReplaceOriginal(ConversionJob job, FileResult file, string sourceFormat, string output, bool copiedSource)
    {
        var source = file.SourcePath;
        if (!job.Preset.Output.ReplaceOriginal || job.Fetcher is not null || !File.Exists(output)
            || FormatRegistry.Detect(output) is not { } format || format.Id != sourceFormat
            || string.Equals(Path.GetFullPath(output), Path.GetFullPath(source), Platform.FileSystemPaths.Comparison))
            return output;
        // One format can cover different kinds of file (TXT: .bat, .py, .log; PPT: .pot; AIFF: .aifc), and the result
        // takes the original's name: only the same extension, or another spelling of it (.jpeg / .jpg), replaces.
        if (!SameKindOfFile(Path.GetExtension(output), Path.GetExtension(source)))
            return output;
        if (copiedSource)
        {
            try
            {
                File.Delete(output);
                file.NoticeKey = "notice.original_unchanged";
                return source;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return output;
            }
        }
        if (_moveToTrash is null)
            return Kept(new Platform.TrashRefusal("trash.no_recycle_bin"), output);

        var staged = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(source))!,
            $".{Path.GetFileName(source)}.{Guid.NewGuid().ToString("N")[..8]}.filee-tmp");
        try
        {
            File.Move(output, staged);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.LogWarning(ex, "Could not move {Output} next to {Source}", output, source);
            return Kept(new Platform.TrashRefusal("trash.cannot_place", ex.Message), output);
        }

        var refusal = _moveToTrash(source);
        file.OriginalInTrash = refusal is null;
        if (refusal is not null)
        {
            // The result goes back to where it was saved.
            try
            {
                File.Move(staged, output);
                return Kept(refusal, output);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _log.LogWarning(ex, "Could not move {Staged} back to {Output}", staged, output);
                return Kept(refusal, staged);
            }
        }
        try
        {
            File.Move(staged, source);
            return source;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The original is in the Trash already: the result goes back to the name it was saved under.
            _log.LogWarning(ex, "Could not rename {Staged} to {Source}", staged, source);
            file.NoticeKey = "notice.original_in_trash";
            file.NoticeReasonKey = "trash.cannot_place";
            file.NoticeDetail = ex.Message;
            try
            {
                File.Move(staged, output);
                return output;
            }
            catch (Exception again) when (again is IOException or UnauthorizedAccessException)
            {
                _log.LogWarning(again, "Could not move {Staged} back to {Output}", staged, output);
                return staged;
            }
        }

        string Kept(Platform.TrashRefusal why, string result)
        {
            _log.LogInformation("Kept the original {Source}: {Reason} {Detail}", source, why.ReasonKey, why.Detail);
            file.NoticeKey = "notice.original_kept";
            file.NoticeReasonKey = why.ReasonKey;
            file.NoticeDetail = why.Detail;
            return result;
        }
    }

    /// <summary>True while another queued or running job still has <paramref name="source"/> to convert.</summary>
    private bool UsedByAnotherJob(ConversionJob job, string source)
    {
        lock (_live)
            return _live.Any(other => !ReferenceEquals(other, job) && other.Files.Any(f =>
                (f.State is FileState.Pending or FileState.Running)
                && string.Equals(f.SourcePath, source, Platform.FileSystemPaths.Comparison)));
    }

    /// <summary>
    /// "Move the original to the Recycle Bin / Trash" (<see cref="OutputRule.TrashOriginalAfterConvert"/>, #1387): once
    /// every result of <paramref name="file"/> is complete and none has the source's format, the source goes to the
    /// Trash. A result of the source's own format is "Replace the original"'s, and a result at the source's own path
    /// would be moved with it, so either leaves the source alone. So does a DVD folder's IFO: it is only the index of
    /// the film, and a VIDEO_TS folder without it plays nowhere. The same goes for a VobSub .idx and its .sub.
    /// When the Trash refuses, the source stays and the file gets a note saying why; nothing is ever deleted for good.
    /// </summary>
    private void TrashOriginal(ConversionJob job, FileResult file, string sourceFormat, IReadOnlyList<string> outputs)
    {
        var source = file.SourcePath;
        if (!job.Preset.Output.TrashOriginalAfterConvert || job.Fetcher is not null || file.OriginalInTrash
            || sourceFormat is "ifo" or "idx" || outputs.Count == 0 || !File.Exists(source))
            return;
        foreach (var output in outputs)
        {
            if (string.Equals(Path.GetFullPath(output), Path.GetFullPath(source), Platform.FileSystemPaths.Comparison))
                return;
            if (Directory.Exists(output))
                continue; // an output folder (Extract)
            if (!File.Exists(output) || FormatRegistry.Detect(output)?.Id == sourceFormat)
                return;
        }

        // The same file dropped on two presets is two jobs: once this one has moved it, the other would fail as not found.
        if (UsedByAnotherJob(job, source))
        {
            _log.LogInformation("Kept the original {Source}: another conversion still uses it", source);
            file.NoticeKey = "notice.trash_original_busy";
            return;
        }

        var refusal = _moveToTrash is null ? new Platform.TrashRefusal("trash.no_recycle_bin") : _moveToTrash(source);
        file.OriginalInTrash = refusal is null;
        if (refusal is null)
            return;
        _log.LogInformation("Kept the original {Source}: {Reason} {Detail}", source, refusal.ReasonKey, refusal.Detail);
        file.NoticeKey = "notice.trash_original_kept";
        file.NoticeReasonKey = refusal.ReasonKey;
        file.NoticeDetail = refusal.Detail;
    }

    /// <summary>Extensions that only spell the same kind of file differently ("Replace the original" may swap them).</summary>
    private static readonly string[][] Spellings =
    [
        [".jpg", ".jpeg", ".jpe", ".jfif"], [".tiff", ".tif"], [".html", ".htm"], [".md", ".markdown"], [".yaml", ".yml"],
        [".mpg", ".mpeg"], [".wav", ".wave"], [".aiff", ".aif"], [".ogg", ".oga"], [".3gp", ".3gpp"], [".m2ts", ".mts"],
        [".mov", ".qt"], [".tex", ".latex"],
    ];

    private static bool SameKindOfFile(string a, string b) =>
        string.Equals(a, b, StringComparison.OrdinalIgnoreCase)
        || Spellings.Any(s => s.Contains(a, StringComparer.OrdinalIgnoreCase) && s.Contains(b, StringComparer.OrdinalIgnoreCase));

    /// <summary>Lets go of <paramref name="path"/> (under the lock): free once nobody holds it.</summary>
    private void Unreserve(string path)
    {
        if (_reservedOutputs.TryGetValue(path, out var reservation) && --reservation.Holders <= 0)
            _reservedOutputs.Remove(path);
    }

    private bool HasReservationIn(string folder) =>
        _reservedOutputs.Keys.Any(p => Platform.FileSystemPaths.Comparer.Equals(Path.GetDirectoryName(Path.GetFullPath(p)), folder));

    /// <summary>
    /// Removes a folder this queue made for outputs once nothing is in it and no running conversion is to write into it
    /// (under the lock). Never a folder that was there before, and never one with anything inside.
    /// </summary>
    private void RemoveIfEmpty(string folder)
    {
        folder = Path.GetFullPath(folder);
        if (!_madeFolders.Contains(folder) || HasReservationIn(folder))
            return;
        try
        {
            if (Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any())
                Directory.Delete(folder);
            _madeFolders.Remove(folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private void Notify(ConversionJob job)
    {
        try
        {
            JobUpdated?.Invoke(this, job);
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "JobUpdated handler threw");
        }
    }

    /// <summary>
    /// Tells every handler the job ended. One that throws (the history couldn't be written) is logged: it would
    /// otherwise end the worker, and no later job would ever start.
    /// </summary>
    private void RaiseFinished(ConversionJob job)
    {
        foreach (var handler in JobFinished?.GetInvocationList().Cast<EventHandler<ConversionJob>>() ?? [])
        {
            try
            {
                handler(this, job);
            }
            catch (Exception ex)
            {
                _log.LogError(ex, "JobFinished handler threw for job {Job}", job.Id);
            }
        }
    }

    private async Task WorkLoopAsync()
    {
        await foreach (var job in _channel.Reader.ReadAllAsync())
        {
            try
            {
                if (job.CancellationToken.IsCancellationRequested)
                {
                    job.State = JobState.Cancelled;
                    if (job.Recovery is { } recovery)
                        await FinishRecoveryAsync(recovery, discard: true);
                    Release(job);
                    Notify(job);
                    RaiseFinished(job);
                    continue;
                }
                await RunAsync(job);
            }
            finally
            {
                lock (_live)
                    _live.Remove(job);
                Interlocked.Decrement(ref _busy);
            }
        }
    }

    /// <summary>
    /// Where every job has its work folder, named by the job's <see cref="ConversionJob.Id"/>: a folder only the user
    /// can open (<see cref="WorkFolders.Root"/>).
    /// </summary>
    public static string DefaultWorkRoot => WorkFolders.Root;

    /// <summary>
    /// Deletes the work folders of jobs a crash, a forced quit or a power cut kept from removing them: intermediate
    /// PDFs, TIFF pages and video frames can take gigabytes, and the OS doesn't empty its temp folder by itself. Only a
    /// job's folder nothing was written in for <paramref name="age"/> goes, so a job still running in another Filee (the
    /// command line) keeps its own; files from a browser have a sweep of their own (<c>WebDrop.DeleteStale</c>).
    /// </summary>
    public static void DeleteStaleWorkFolders(string workRoot, TimeSpan age)
    {
        try
        {
            var root = new DirectoryInfo(workRoot);
            // A work root (or a folder in it) may be a link to somewhere else: never follow one.
            if (!root.Exists || root.LinkTarget is not null)
                return;
            foreach (var folder in root.EnumerateDirectories())
            {
                if (!IsJobId(folder.Name) || folder.LinkTarget is not null)
                    continue;
                try
                {
                    if (DateTime.UtcNow - LastWrite(folder) > age)
                        TryDelete(folder.FullName);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Something in it can't be read: it stays, and the other folders are still looked at.
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }

        static bool IsJobId(string name) => name.Length == 10 && name.All(char.IsAsciiHexDigitLower);

        // A folder's own time changes only when an entry right inside it does: a long job writes deeper down. Links
        // inside are not followed, and a folder that can't be read throws (the job's folder then stays).
        static DateTime LastWrite(DirectoryInfo folder)
        {
            var last = folder.LastWriteTimeUtc;
            var everything = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                AttributesToSkip = FileAttributes.ReparsePoint,
                IgnoreInaccessible = false,
            };
            foreach (var entry in folder.EnumerateFileSystemInfos("*", everything))
            {
                if (entry.LastWriteTimeUtc > last)
                    last = entry.LastWriteTimeUtc;
            }
            return last;
        }
    }

    private static void TryDelete(string dir)
    {
        try
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
        catch (IOException) { /* a viewer may still hold a temp file; the OS cleans temp eventually */ }
        catch (UnauthorizedAccessException) { }
    }

    public async ValueTask DisposeAsync()
    {
        _channel.Writer.TryComplete();
        await _worker;
    }

    /// <summary>Allocates final output paths according to the preset's <see cref="OutputRule"/>.</summary>
    private sealed class FinalAllocator(JobQueue queue, OutputRule rule, OutputPathResolver.Tokens tokens,
        RecoveryRun? recovery = null, int sourceIndex = 0) : IOutputAllocator
    {
        /// <summary>
        /// Every path handed out, and whether it is this conversion's alone: nothing was there before (not a file it
        /// overwrites) and no other conversion had it.
        /// </summary>
        private readonly List<(string Path, bool Own)> _allocated = [];
        private readonly Dictionary<string, string> _staged = new(ReservedPaths);

        /// <summary>How many paths were handed out: an output and the picture folder that goes with it are two.</summary>
        public int Handed => _allocated.Count;
        public bool StagesOutputs => recovery is not null;

        public string? Allocate(string extension, string? suffix = null)
        {
            string? path;
            // Reserve under a lock so two parallel files never pick the same name.
            lock (queue._reservedOutputs)
            {
                path = OutputPathResolver.Resolve(rule, tokens, extension,
                    p => File.Exists(p) || Directory.Exists(p) ||
                         queue._reservedOutputs.ContainsKey(recovery is null ? p : Path.GetFullPath(p)), suffix);
                if (path is null)
                    return null;
                if (recovery is not null)
                    path = Path.GetFullPath(path);

                var nothingThere = !File.Exists(path) && !Directory.Exists(path);
                // "Overwrite" and a confirmed path hand the same name out again: that is one output, so it is reserved
                // once. A second reservation would outlive the job and keep the name taken, so the next conversion
                // writes "name (2)" although nothing is there.
                if (!_allocated.Any(a => string.Equals(a.Path, path, StringComparison.OrdinalIgnoreCase)))
                    _allocated.Add((path, queue.Reserve(path) && nothingThere));
                var folder = Path.GetFullPath(Path.GetDirectoryName(path)!);
                if (!Directory.Exists(folder))
                {
                    Directory.CreateDirectory(folder);
                    queue._madeFolders.Add(folder);
                }
            }
            // An empty extension asks for a folder (archive extraction): the converter creates it.
            if (recovery is null)
                return path;

            var temporary = BatchRecovery.TemporaryPath(recovery.Id, path);
            _staged.Add(temporary, path);
            // The allocator is synchronous. Never wait for disk while holding the reservation lock.
            recovery.RecordAsync(new(sourceIndex, BatchProgressStage.Temporary, temporary, new HistoryOutput { Path = path }))
                .GetAwaiter().GetResult();
            return temporary;
        }

        public async Task<IReadOnlyList<string>> PublishAsync(IReadOnlyList<string> outputs, CancellationToken ct)
        {
            if (recovery is null || outputs.Count == 0)
                return outputs;

            // A multi-frame input can surprise a still-image route. Its files can still convert, but a journal
            // that tracks one result per input cannot safely resume this batch.
            if (outputs.Count != 1 || _staged.Count != 1)
                await recovery.AbandonAsync();

            List<string> published = new(outputs.Count);
            foreach (var temporary in outputs)
            {
                ct.ThrowIfCancellationRequested();
                var path = _staged[temporary];
                using (var stream = new FileStream(temporary, FileMode.Open, FileAccess.Write, FileShare.Read))
                    stream.Flush(flushToDisk: true);
                var info = new FileInfo(temporary);
                var output = new HistoryOutput { Path = path, Length = info.Length, WrittenUtc = info.LastWriteTimeUtc };
                await recovery.RecordAsync(new(sourceIndex, BatchProgressStage.Ready, temporary, output));
                ct.ThrowIfCancellationRequested();
                File.Move(temporary, path, overwrite: false);
                await recovery.RecordAsync(new(sourceIndex, BatchProgressStage.Published, temporary, output));
                published.Add(path);
            }
            return published;
        }

        /// <summary>The one output was moved to <paramref name="to"/> (next to its source): its name goes with it.</summary>
        public void Moved(string from, string to)
        {
            lock (queue._reservedOutputs)
            {
                var index = _allocated.FindIndex(a => string.Equals(a.Path, from, StringComparison.OrdinalIgnoreCase));
                if (index < 0)
                    return;
                // Finished and in its place: nothing to undo there any more.
                _allocated[index] = (to, false);
                queue.Unreserve(from);
                queue.Reserve(to);
            }
        }

        /// <summary>
        /// Frees the names handed out but not in <paramref name="except"/> (the outputs the engine returned, which stay
        /// taken until the job ends).
        /// </summary>
        public void Release(IEnumerable<string> except)
        {
            foreach (var temporary in _staged.Keys)
                queue.DeleteStagedFile(temporary);
            var kept = except.ToHashSet(ReservedPaths);
            lock (queue._reservedOutputs)
            {
                foreach (var (path, _) in _allocated)
                {
                    if (!kept.Contains(path))
                        queue.Unreserve(path);
                }
                _allocated.Clear();
            }
        }

        /// <summary>
        /// Undoes a conversion that failed or was cancelled: deletes what it started writing at paths that were its
        /// alone (never a file it was to overwrite, nor one another conversion had too), so no half-written file is left
        /// where the user expects a finished one; frees every name, so trying again gets the same one instead of
        /// "name (2)"; and removes a folder it made for them if that left it empty.
        /// </summary>
        public void Discard()
        {
            foreach (var temporary in _staged.Keys)
                queue.DeleteStagedFile(temporary);
            lock (queue._reservedOutputs)
            {
                foreach (var (path, own) in _allocated)
                {
                    if (!StagesOutputs && own && queue._reservedOutputs.TryGetValue(path, out var reservation) && !reservation.Shared)
                        TryDeleteOutput(path);
                    queue.Unreserve(path);
                }
                foreach (var folder in _allocated.Select(a => Path.GetDirectoryName(Path.GetFullPath(a.Path))!)
                             .Distinct(Platform.FileSystemPaths.Comparer).ToList())
                    queue.RemoveIfEmpty(folder);
                _allocated.Clear();
            }
        }

        private void TryDeleteOutput(string path)
        {
            try
            {
                if (File.Exists(path))
                    File.Delete(path);
                else if (Directory.Exists(path))
                    Directory.Delete(path, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                queue._log.LogWarning(ex, "Could not delete the unfinished output {Output}", path);
            }
        }
    }

    /// <summary>Allocates unique paths inside the job's work directory for intermediate files.</summary>
    private sealed class TempAllocator(string workDir, string baseName) : IOutputAllocator
    {
        public string? Allocate(string extension, string? suffix = null)
        {
            var dir = Path.Combine(workDir, Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(dir);
            var ext = extension.TrimStart('.');
            return Path.Combine(dir, ext.Length == 0 ? $"{baseName}{suffix}" : $"{baseName}{suffix}.{ext}");
        }
    }
}
