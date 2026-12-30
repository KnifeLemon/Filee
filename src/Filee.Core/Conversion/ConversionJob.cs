// State of one "drop" — a batch of files converted with one preset.

using Filee.Core.Formats;
using Filee.Core.Presets;

namespace Filee.Core.Conversion;

public enum JobState
{
    Queued,
    Running,
    Completed,
    CompletedWithErrors,
    Failed,
    Cancelled,
}

public enum FileState
{
    Pending,
    Running,
    Done,
    Skipped,
    Failed,
    Cancelled,
}

/// <summary>Result for one source file of a job.</summary>
public sealed class FileResult
{
    /// <summary>
    /// The file converted. For a source the job fetches first (<see cref="ConversionJob.Fetcher"/>) a placeholder
    /// until it has been saved, then where it was saved.
    /// </summary>
    public required string SourcePath { get; set; }

    /// <summary>Identified once by drop/CLI input handling; format lookup itself never touches the filesystem.</summary>
    public bool IsFolder { get; init; }
    public FileState State { get; set; } = FileState.Pending;
    public double Progress { get; set; }
    public List<string> Outputs { get; } = [];

    /// <summary>Localization key of the error (e.g. <c>error.no_route</c>), if any.</summary>
    public string? ErrorKey { get; set; }

    /// <summary>The actual request whose initial route planning failed, or null for other failures.</summary>
    public RouteRequest? FailedRoute { get; set; }

    /// <summary>The job's fetcher saves this source first (a file from a browser).</summary>
    public bool NeedsFetch { get; init; }

    /// <summary>The fetcher has saved it (<see cref="SourcePath"/> is the saved file now).</summary>
    public bool Saved { get; set; }

    /// <summary>Bytes saved so far by the fetcher (the last count once it is saved); null before it starts.</summary>
    public TransferProgress? Transfer { get; set; }

    /// <summary>Raw error detail for logs / tooltips.</summary>
    public string? ErrorDetail { get; set; }

    /// <summary>
    /// Localization key of a note on a file that converted (e.g. <c>notice.pdf_not_smaller</c>: compressing saved
    /// nothing, so the PDF was copied as it is), if any.
    /// </summary>
    public string? NoticeKey { get; set; }

    /// <summary>Why, after the notice in brackets: a localization key (why the original was kept), or null.</summary>
    public string? NoticeReasonKey { get; set; }

    /// <summary>The system's own words after <see cref="NoticeReasonKey"/> (not localized), or null.</summary>
    public string? NoticeDetail { get; set; }

    /// <summary>What the notice counted, shown after it while <see cref="NoticeKey"/> is still its key.</summary>
    public CountedNotice? NoticeCounts { get; set; }

    /// <summary>
    /// A picture it became stayed under the preset's minimum size (#662). Apart from <see cref="NoticeKey"/>, which a
    /// later note (the original kept or copied) replaces: both are shown.
    /// </summary>
    public bool UnderMinimumSize { get; set; }

    /// <summary>There is a note to show: <see cref="NoticeKey"/>, <see cref="UnderMinimumSize"/> or both.</summary>
    public bool HasNotice => NoticeKey is not null || UnderMinimumSize;

    /// <summary>
    /// The note says why the result has no text (#2451). Unlike the other notes it is about what the user converted the
    /// file for, so the donut opens the toast for it, and for as long as an error. Not for an e-book, such as a
    /// comic, where nobody misses text.
    /// </summary>
    public bool LacksText => State == FileState.Done
        && NoticeKey is ("notice.only_pictures" or "notice.only_pictures_ocr")
        && FormatRegistry.Detect(SourcePath)?.Category != FormatCategory.Ebook;

    /// <summary>"Replace the original" sent the source to the Recycle Bin / Trash (its path may now hold the result).</summary>
    public bool OriginalInTrash { get; set; }

    /// <summary>
    /// Referenced document font families that weren't installed before rendering. Conversion still completes with the
    /// renderer's substitutions; the UI can offer trusted sources afterwards.
    /// </summary>
    public IReadOnlyList<string> MissingFonts { get; set; } = [];
}

/// <summary>The source, target and constraints of a route planning request.</summary>
public sealed record RouteRequest(string Source, string Target, bool Frames = false, bool Shaping = false,
    bool MotionPhoto = false, bool LivePhoto = false, bool Ocr = false, bool Translate = false, bool Metadata = false, bool Upscale = false);

/// <summary>A batch of files converted with one preset.</summary>
public sealed class ConversionJob
{
    private readonly CancellationTokenSource _cts = new();

    /// <param name="fetcher">Saves sources that aren't files yet before they are converted (files from a browser).</param>
    public ConversionJob(IReadOnlyList<string> sources, Preset preset, string presetDisplayName, ISourceFetcher? fetcher = null,
        IReadOnlySet<string>? folderSources = null)
    {
        // A Shapefile's .dbf, .shx, .prj, ... dropped with its .shp are part of it, not files to convert on their own;
        // multiple IFOs (and sibling VOBs/BUPs) of one VIDEO_TS folder collapse to one IFO so the disc converts once. An
        // archive target takes the files as they are, in one archive or one each, so every file chosen stays.
        if (!preset.IsCopyToFolder)
        {
            var nonFolders = Formats.CompanionFiles.WithoutCompanions(sources.Where(s => folderSources?.Contains(s) != true).ToList());
            if (Formats.FormatRegistry.FindById(preset.TargetFormat)?.Category != Formats.FormatCategory.Archive)
                nonFolders = Formats.DvdVideoFolders.Collapse(nonFolders);
            var mainFiles = nonFolders.ToHashSet(Platform.FileSystemPaths.Comparer);
            sources = sources.Where(s => folderSources?.Contains(s) == true || mainFiles.Contains(s)).ToList();
        }
        Preset = preset.Clone(); // later edits of the preset must not affect a running job
        PresetDisplayName = presetDisplayName;
        Fetcher = fetcher;
        Files = sources.Select(s => new FileResult { SourcePath = s, IsFolder = folderSources?.Contains(s) == true, NeedsFetch = fetcher?.Fetches(s) ?? false }).ToList();
    }

    public string Id { get; } = Guid.NewGuid().ToString("N")[..10];
    public DateTime CreatedAt { get; internal init; } = DateTime.Now;
    internal bool RecordBatchProgress { get; init; }
    internal JobQueue.RecoveryRun? Recovery { get; init; }

    /// <summary>The source files, as <see cref="FileResult.SourcePath"/> currently names them.</summary>
    public IReadOnlyList<string> Sources => Files.Select(f => f.SourcePath).ToList();

    /// <summary>Saves the sources that aren't files yet when the job runs; null when all of them are files.</summary>
    public ISourceFetcher? Fetcher { get; }
    public Preset Preset { get; }
    public string PresetDisplayName { get; }

    /// <summary>
    /// Asks for the password of an encrypted archive while the job runs (#1791); null (or an empty answer) gives up and
    /// the file fails as before. Null for a job nobody can be asked about (the command line, watched folders).
    /// </summary>
    public Func<ArchivePasswordRequest, CancellationToken, Task<string?>>? AskArchivePassword { get; init; }

    /// <summary>
    /// The archive password tried first: the one given beforehand (<c>filee --password</c>), then the last one that
    /// opened an archive of this job, so a batch with one password asks once. In memory only.
    /// </summary>
    public ArchivePassword? ArchivePassword { get; set; }

    /// <summary>Lets one archive of the job at a time ask for its password and try it.</summary>
    internal SemaphoreSlim ArchivePasswordGate { get; } = new(1, 1);

    /// <summary>Set to 1 once this batch logs that ImageMagick waited for free physical memory.</summary>
    internal int MemoryWaitLogged;
    public IReadOnlyList<FileResult> Files { get; }
    public JobState State { get; internal set; } = JobState.Queued;

    /// <summary>Overall progress 0..1.</summary>
    public double Progress => Files.Count == 0 ? 1 : Files.Average(f => f.Progress);

    /// <summary>Every file written by the job.</summary>
    public IEnumerable<string> Outputs => Files.SelectMany(f => f.Outputs);

    public CancellationToken CancellationToken => _cts.Token;

    /// <summary>
    /// What the job's fetcher is saving now, summed over the files being saved (several download at once), or null
    /// when none is. The total is known only when every one of them says its size.
    /// </summary>
    public JobTransfer? Transfer()
    {
        var fetched = Files.Where(f => f.NeedsFetch)
            // Read once: the queue's threads replace these values while the UI reads them.
            .Select(f => (f.Transfer, f.Saved, Active: f.State == FileState.Running && !f.Saved))
            .ToList();
        var active = fetched.Where(f => f.Active).Select(f => f.Transfer).OfType<TransferProgress>().ToList();
        if (active.Count == 0)
            return null;
        long? total = active.All(t => t.Total is not null) ? active.Sum(t => t.Total!.Value) : null;
        return new JobTransfer(active.Sum(t => t.Bytes), total, fetched.Count(f => f.Saved), fetched.Count,
            fetched.Sum(f => f.Transfer?.Bytes ?? 0));
    }

    /// <summary>Requests cancellation. Running engines stop as soon as they can.</summary>
    public void Cancel() => _cts.Cancel();
}

/// <summary>
/// Brings sources that aren't files yet onto disk when their job runs: files dragged out of a web browser are saved
/// (or downloaded) then, so the download shows its progress and errors like the conversion.
/// </summary>
public interface ISourceFetcher
{
    /// <summary>True for a source this fetcher saves (the others are files already).</summary>
    bool Fetches(string source);

    /// <summary>Saves the file <paramref name="source"/> stands for and returns its path.</summary>
    /// <exception cref="ConversionRefusedException">A reason the user can act on (a web page instead of a file, …).</exception>
    Task<string> FetchAsync(string source, IProgress<TransferProgress> progress, CancellationToken cancellationToken);

    /// <summary>
    /// The job is over (finished, failed or cancelled before it ran): delete what only the conversion needed. Called
    /// once, before <see cref="JobQueue.JobFinished"/>.
    /// </summary>
    void Release(ConversionJob job);
}

/// <summary>How far saving one source has come: bytes so far, and the size when the source says it.</summary>
public readonly record struct TransferProgress(long Bytes, long? Total)
{
    /// <summary>0..1, or null when the size isn't known.</summary>
    public double? Fraction => Total is > 0 ? Math.Clamp((double)Bytes / Total.Value, 0, 1) : null;
}

/// <summary>What a job is saving now (see <see cref="ConversionJob.Transfer"/>).</summary>
/// <param name="Bytes">Bytes saved so far by the files being saved.</param>
/// <param name="Total">Their size together, or null when one of them doesn't say.</param>
/// <param name="Saved">Files of the job already saved.</param>
/// <param name="Count">Files of the job that are saved first.</param>
/// <param name="Received">Every byte saved so far, finished files included: it only grows, for the speed.</param>
public readonly record struct JobTransfer(long Bytes, long? Total, int Saved, int Count, long Received);

/// <summary>A count in a notice: a localization key that takes it as <c>{0}</c> ("tables: {0}"), and the count.</summary>
public sealed record NoticeCount(string Key, int Count);

/// <summary>The counts of the notice <paramref name="Key"/>.</summary>
public sealed record CountedNotice(string Key, IReadOnlyList<NoticeCount> Counts);
