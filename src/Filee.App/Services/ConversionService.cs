// UI-facing wrapper around JobQueue: starts jobs, keeps bindable lists for the toast window and records history.
// Jobs started from the donut are first shown by its progress ring and only appear in the toast when the ring
// hands them over (long job, failure, or a new drag).

using System.Collections.ObjectModel;
using Avalonia.Threading;
using Filee.App.ViewModels;
using Filee.Core.Conversion;
using Filee.Core.History;
using Filee.Core.Localization;
using Filee.Core.Platform;
using Filee.Core.Presets;
using Filee.Core.Settings;
using Filee.Core.Web;
using Filee.Engines.Magick;
using Microsoft.Extensions.Logging;

namespace Filee.App.Services;

public sealed class ConversionService
{
    private static readonly TimeSpan KeepSuccess = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan KeepErrors = TimeSpan.FromSeconds(15);

    /// <summary>After this many fully successful conversions Filee asks once for a star or feedback.</summary>
    public const int FeedbackAfterConversions = 3;

    private readonly JobQueue _queue;
    private readonly UserDataStore _store;
    private readonly ILocalizer _loc;
    private readonly IPlatformServices _platform;
    private readonly WebDownloader _downloader;
    private readonly ToastLifetime<JobViewModel> _toastLifetime;
    private readonly ToastLifetime<CodesNotice> _codeLifetime;
    private readonly HashSet<JobViewModel> _visibleToasts = [];
    private readonly HashSet<CodesNotice> _visibleCodeToasts = [];
    private CancellationTokenSource? _activeRead;
    private readonly HashSet<JobViewModel> _feedbackAfterDismiss = [];
    private readonly ILogger<ConversionService>? _log;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, JobViewModel> _byId = new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, TaskCompletionSource<ConversionJob>> _waiting = new();

    /// <summary>Jobs that came from a watch folder: job id → rule id (for the history and for retrying).</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> _watchJobs = new();

    /// <summary>Jobs whose results go on the clipboard when they finish (the clipboard shortcut).</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> _clipboardJobs = new();

    public ConversionService(JobQueue queue, UserDataStore store, ILocalizer loc, IPlatformServices platform, WebDownloader downloader,
        ILogger<ConversionService>? log = null)
    {
        _log = log;
        _queue = queue;
        _store = store;
        _loc = loc;
        _platform = platform;
        _downloader = downloader;
        _toastLifetime = new ToastLifetime<JobViewModel>(Remove, (action, delay) => ScheduleToastDismissal(action, delay));
        _codeLifetime = new ToastLifetime<CodesNotice>(RemoveCodeNotice, (action, delay) => ScheduleToastDismissal(action, delay));
        _queue.JobUpdated += OnJobUpdated;
        _queue.JobFinished += OnJobFinished;
    }

    /// <summary>All jobs that are running or finished recently, newest first. UI thread only.</summary>
    public ObservableCollection<JobViewModel> Jobs { get; } = [];

    /// <summary>Requested toast cards, including those waiting for screen space. UI thread only.</summary>
    public ObservableCollection<JobViewModel> ToastJobs { get; } = [];

    /// <summary>Result cards of "Read QR code", one per picture. Cards with codes stay until closed.</summary>
    public ObservableCollection<CodesNotice> CodeNotices { get; } = [];

    /// <summary>Most pictures one "Read QR code" drop reads, so a huge drop stays quick.</summary>
    public const int MaxCodePictures = 50;

    internal Func<Action, TimeSpan, IDisposable> ScheduleToastDismissal { get; set; } =
        (action, delay) => DispatcherTimer.RunOnce(action, delay);

    /// <summary>
    /// Raised once (UI thread) when the user has had a few successful conversions and the toast has gone: time to
    /// ask for a GitHub star or feedback.
    /// </summary>
    public event EventHandler? FeedbackDue;

    /// <summary>
    /// Asks for the password of an encrypted archive in a job the user started (#1791). Watched folders don't ask: no
    /// one may be at the computer, so such a file fails as before.
    /// </summary>
    public Func<ArchivePasswordRequest, CancellationToken, Task<string?>>? AskArchivePassword { get; set; }

    /// <summary>Raised (UI thread) when a job the user started finished: any job but a watched folder's.</summary>
    public event EventHandler? UserJobFinished;

    /// <summary>Starts converting files with a preset.</summary>
    /// <param name="files">Source files.</param>
    /// <param name="preset">Preset to apply.</param>
    /// <param name="showInToast">False when another view (the donut's progress ring) displays the job first.</param>
    /// <param name="web">
    /// The browser drop <paramref name="files"/> stand for: the job saves them first, into the folder Settings ›
    /// General names for files from a browser. The job owns it from now on (disposed here when nothing starts).
    /// </param>
    /// <param name="toClipboard">The results go on the clipboard when the job has finished (the clipboard shortcut).</param>
    /// <param name="recoverable">
    /// Save eligible local batches for recovery on Home (#2399). Watch folders opt out.
    /// </param>
    /// <returns>The job's view model, or null when there was nothing to convert.</returns>
    public JobViewModel? Start(IReadOnlyList<string> files, Preset preset, bool showInToast = true, WebDrop? web = null,
        bool toClipboard = false, bool recoverable = true)
    {
        if (files.Count == 0 || preset.IsGroup || preset.IsTool && !preset.IsCopyToFolder || preset.IsCopyToFolder && preset.Output.AskEveryTime)
        {
            web?.Dispose();
            return null;
        }
        // A preset on "Default" saves where Settings > General says (read now, so a changed default applies at once).
        preset = WithBrowserSaveFolder(_store.Settings.WithDefaultOutput(preset));
        if ((preset.Translate.Enabled || preset.Media.TranslateCaptions) && string.IsNullOrWhiteSpace(preset.Translate.Model) && !string.IsNullOrWhiteSpace(_store.Settings.PreferredTranslateModel))
        {
            preset = preset.Clone();
            preset.Translate.Model = _store.Settings.PreferredTranslateModel;
        }
        WebDropFetcher? fetcher = null;
        if (web is not null)
        {
            var options = BrowserDropOptions();
            if (preset.IsCopyToFolder)
                options = options with { SaveOnlyConverted = true };
            else if (web.SaveOnlyConverted is { } only)
                options = options with { SaveOnlyConverted = only };
            fetcher = web.CreateFetcher(options, _downloader);
            // "Next to the source" is the download folder, also when the original is only kept until converted.
            preset = fetcher.Apply(preset);
        }
        else
        {
            // A file that came in through a shortcut is saved next to the shortcut, not next to its target (#1706).
            preset = Filee.Core.Platform.ShortcutFolders.Shared.Apply(preset, files);
            // A DVD in the drive (#1606) is named after the disc and saved in Downloads: the disc can't be written.
            preset = Filee.Core.Formats.DvdVideoFolders.ForDiscs(preset, files, _platform.DownloadsFolder);
        }
        var folders = files.Where(Directory.Exists).ToHashSet(Filee.Core.Platform.FileSystemPaths.Comparer);
        var job = _queue.Enqueue(files, preset, _loc.DisplayName(preset), fetcher, folders, AskArchivePassword,
            recoverable: recoverable && web is null && !toClipboard);
        if (toClipboard)
        {
            _clipboardJobs[job.Id] = 0;
            // It may have finished already (nothing to convert): OnJobFinished found no mark then.
            if (job.State is not (JobState.Queued or JobState.Running) && _clipboardJobs.TryRemove(job.Id, out _))
                Dispatcher.UIThread.Post(() => CopyResults(job));
        }
        return Track(job, showInToast);
    }

    /// <summary>
    /// Runs "Read QR code" on <paramref name="files"/>: Apple Vision on macOS with ZXing.Net as fallback (and on
    /// Windows / Linux), one toast card per picture. Writes no file and cancels any earlier run still going.
    /// </summary>
    public void ReadCodes(IReadOnlyList<string> files)
    {
        if (files.Count == 0)
            return;
        CancelReading();
        var batch = files.Take(MaxCodePictures).Distinct(StringComparer.Ordinal).ToList();
        var cts = new CancellationTokenSource();
        _activeRead = cts;
        _ = Task.Run(() => ReadCodesBatch(batch, cts.Token), cts.Token);
    }

    /// <summary>Stops an in-flight "Read QR code" run, if any.</summary>
    public void CancelReading()
    {
        try
        {
            _activeRead?.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
        _activeRead?.Dispose();
        _activeRead = null;
    }

    private void ReadCodesBatch(IReadOnlyList<string> files, CancellationToken cancellationToken)
    {
        foreach (var path in files)
        {
            if (cancellationToken.IsCancellationRequested)
                return;
            IReadOnlyList<DecodedCode>? codes = null;
            string? error = null;
            try
            {
                codes = _platform.ReadCodes(path);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _log?.LogWarning(ex, "Apple Vision could not read codes in {File}", path);
            }
            if (codes is null || codes.Count == 0)
            {
                try
                {
                    var zxing = CodeReader.Read(path, cancellationToken);
                    codes = (codes ?? []).Concat(zxing)
                        .GroupBy(c => c.Text, StringComparer.Ordinal)
                        .Select(g => g.First())
                        .ToList();
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    _log?.LogWarning(ex, "Reading codes in {File} failed", path);
                    if (codes is null or { Count: 0 })
                        error = ex.Message;
                }
            }
            var found = codes ?? [];
            var reported = found;
            var failure = error;
            Dispatcher.UIThread.Post(() =>
            {
                if (cancellationToken.IsCancellationRequested)
                    return;
                AddCodeNotice(new CodesNotice(path, reported, _loc, RemoveCodeNotice, failure));
            });
        }
    }

    private void AddCodeNotice(CodesNotice notice)
    {
        CodeNotices.Insert(0, notice);
        // Codes stay until closed; the "no code" and error cards go like any other notice.
        if (!notice.HasCodes)
            _codeLifetime.Finished(notice, KeepSuccess, _visibleCodeToasts.Contains(notice) || CodeNotices.Count == 1);
    }

    private void RemoveCodeNotice(CodesNotice notice)
    {
        _codeLifetime.Forget(notice);
        _visibleCodeToasts.Remove(notice);
        CodeNotices.Remove(notice);
    }

    /// <summary>The toast reports real layout visibility; waiting and hidden cards spend no dismissal time.</summary>
    internal void SetCodeNoticeVisible(CodesNotice notice, bool visible)
    {
        if (visible) _visibleCodeToasts.Add(notice);
        else _visibleCodeToasts.Remove(notice);
        _codeLifetime.SetVisible(notice, visible);
    }

    /// <summary>Reads recovery records off the UI thread, without starting a conversion.</summary>
    internal Task<IReadOnlyList<InterruptedBatch>> ReadInterruptedBatchesAsync() => Task.Run(_queue.GetInterruptedBatches);

    /// <summary>Starts the pending files in a saved batch and shows the normal conversion toast.</summary>
    internal async Task<bool> ResumeBatchAsync(Guid id)
    {
        if (await Task.Run(() => _queue.ResumeBatch(id)) is not { } job)
            return false;

        var vm = Track(job, showInToast: true);
        // A small batch can finish while Resume is returning to the UI thread.
        if (!vm.IsRunning)
            FinishToast(vm);
        return true;
    }

    /// <summary>Forgets a saved batch and cleans up its staging files off the UI thread.</summary>
    internal Task<bool> DismissBatchAsync(Guid id) => Task.Run(() => _queue.DismissBatch(id));

    private JobViewModel Track(ConversionJob job, bool showInToast)
    {
        var vm = new JobViewModel(job, _loc, _platform, Remove, RetryFailed);
        _byId[job.Id] = vm;
        Jobs.Insert(0, vm);
        if (showInToast)
            ToastJobs.Insert(0, vm);
        return vm;
    }

    /// <summary>The existing save picker, before creating a job; cancellation releases browser data.</summary>
    internal async Task<JobViewModel?> AskThenStartAsync(IReadOnlyList<string> files, Preset preset, WebDrop? web,
        Func<Preset, bool, Task<Preset?>> choose, bool toClipboard = false)
    {
        try
        {
            var running = _store.Settings.WithDefaultOutput(preset);
            var one = AskedLocation.MakesOneResult(running, files.Count)
                && !(running.IsCopyToFolder && Directory.Exists(files[0]));
            if (await choose(running, one) is not { } asked)
                return null;
            var job = Start(files, asked, web: web, toClipboard: toClipboard);
            web = null;
            return job;
        }
        finally { web?.Dispose(); }
    }

    /// <summary>
    /// Converts a watch folder's files again (rule id, files, preset as the job ran it): WatchFolderService sets it, so
    /// a retry also does what the folder does afterwards (moving originals).
    /// </summary>
    public Func<string, IReadOnlyList<string>, Preset, Task>? WatchRetry { get; set; }

    /// <summary>
    /// Converts files that failed again with the preset their job ran with (shown in the toast). Files that are no
    /// longer there are left out. Files of a watch folder go through <see cref="WatchRetry"/>.
    /// </summary>
    /// <returns>The new job, or null when none of the files is left or the watch folder converts them.</returns>
    public JobViewModel? Retry(IEnumerable<string> sources, Preset preset, string? watchRuleId = null)
    {
        var files = sources.Where(Exists).Distinct(StringComparer.Ordinal).ToList();
        if (files.Count == 0)
            return null;
        // History keeps no PDF password: it comes from the preset when that still has one (else the job refuses).
        if (preset.Pdf.PasswordLeftOut && _store.FindPreset(preset.Id)?.Pdf.Password is { Length: > 0 } password)
        {
            preset = preset.Clone();
            preset.Pdf.Password = password;
            preset.Pdf.PasswordLeftOut = false;
        }
        if (watchRuleId is not null && WatchRetry is { } watchRetry)
        {
            _ = watchRetry(watchRuleId, files, preset);
            return null;
        }
        return Start(files, preset, recoverable: watchRuleId is null);
    }

    /// <summary>
    /// Saves a browser drop's files for a tool (the crop overlay) or the Home page's list, which need them on disk before
    /// anything else happens: always into the download folder, as the tool shows and keeps working on the original, and
    /// the list's conversions save next to them. Files that can't be saved are left out (<paramref name="failed"/> hears
    /// why). The drop is done afterwards.
    /// </summary>
    public async Task<IReadOnlyList<string>> SaveBrowserFilesAsync(WebDrop web, Action<string, Exception> failed)
    {
        try
        {
            var fetcher = web.CreateFetcher(BrowserDropOptions() with { SaveOnlyConverted = false }, _downloader);
            var saved = new List<string>();
            foreach (var placeholder in web.Placeholders)
            {
                try
                {
                    saved.Add(await fetcher.FetchAsync(placeholder, new Progress<TransferProgress>(), CancellationToken.None));
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    failed(placeholder, ex);
                }
            }
            return saved;
        }
        finally
        {
            web.Dispose();
        }
    }

    /// <summary>
    /// A Copy to folder that saves into the folder for files from a browser (#1617): that folder as it is set now, or
    /// Downloads.
    /// </summary>
    internal Preset WithBrowserSaveFolder(Preset preset)
    {
        if (!preset.IsCopyToFolder || !preset.Output.BrowserSaveFolder)
            return preset;
        var copy = preset.Clone();
        copy.Output.Location = OutputLocation.CustomFolder;
        copy.Output.CustomFolder = BrowserDropOptions().Folder;
        // Made like a normal browser save makes it; if it can't be, the copy says the folder is missing.
        try
        {
            Directory.CreateDirectory(copy.Output.CustomFolder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
        }
        return copy;
    }

    /// <summary>Where files dragged from a browser are saved, as Settings › General says now.</summary>
    public WebDropOptions BrowserDropOptions()
    {
        var settings = _store.Settings.BrowserDrops;
        var folder = string.IsNullOrWhiteSpace(settings.Folder) ? _platform.DownloadsFolder : settings.Folder.Trim();
        return new WebDropOptions(folder, settings.SaveOnlyConverted, settings.AllowLocalNetwork);
    }

    /// <summary>True when a source file (or folder) is still where it was.</summary>
    public static bool Exists(string path) => File.Exists(path) || Directory.Exists(path);

    private void RetryFailed(JobViewModel vm)
    {
        var watchRuleId = _watchJobs.GetValueOrDefault(vm.Job.Id);
        var failed = vm.FailedSources.ToList();
        Remove(vm);
        Retry(failed, vm.Job.Preset, watchRuleId);
    }

    /// <summary>
    /// Converts like <see cref="Start"/> (shown in the toast and history) and completes when the job has finished.
    /// Callable from any thread; used by watch folders.
    /// </summary>
    /// <param name="watchRuleId">The watch folder the files come from; recorded in the history.</param>
    public async Task<ConversionJob?> RunAsync(IReadOnlyList<string> files, Preset preset, string? watchRuleId = null)
    {
        var vm = await Dispatcher.UIThread.InvokeAsync(() =>
        {
            var started = Start(files, preset, recoverable: watchRuleId is null);
            if (started is not null && watchRuleId is not null)
                _watchJobs[started.Job.Id] = watchRuleId;
            return started;
        });
        if (vm is null)
            return null;
        var finished = _waiting.GetOrAdd(vm.Job.Id, _ => new TaskCompletionSource<ConversionJob>(TaskCreationOptions.RunContinuationsAsynchronously));
        // The job may have finished before the wait was registered.
        if (vm.Job.State is not (JobState.Queued or JobState.Running))
            finished.TrySetResult(vm.Job);
        var job = await finished.Task;
        _waiting.TryRemove(job.Id, out _);
        return job;
    }

    /// <summary>Completes when <paramref name="vm"/>'s job has ended, however it ended.</summary>
    public async Task WhenFinished(JobViewModel vm)
    {
        var finished = _waiting.GetOrAdd(vm.Job.Id, _ => new TaskCompletionSource<ConversionJob>(TaskCreationOptions.RunContinuationsAsynchronously));
        // The job may have finished before the wait was registered.
        if (vm.Job.State is not (JobState.Queued or JobState.Running))
            finished.TrySetResult(vm.Job);
        await finished.Task;
        _waiting.TryRemove(vm.Job.Id, out _);
    }

    /// <summary>Moves a job into the toast window (no-op if it is already there or gone).</summary>
    public void ShowInToast(JobViewModel vm)
    {
        if (Jobs.Contains(vm) && !ToastJobs.Contains(vm))
        {
            // A completed donut-ring job may already have a cleanup timer; queueing it pauses that timer.
            _toastLifetime.SetVisible(vm, false);
            ToastJobs.Insert(0, vm);
        }
    }

    /// <summary>The toast reports real layout visibility; waiting and hidden cards spend no dismissal time.</summary>
    internal void SetToastVisible(JobViewModel vm, bool visible)
    {
        if (visible) _visibleToasts.Add(vm);
        else _visibleToasts.Remove(vm);
        _toastLifetime.SetVisible(vm, visible);
    }

    private void OnJobUpdated(object? sender, ConversionJob job)
    {
        // Called from worker threads, possibly many times per second: coalesce into one UI update.
        if (_byId.TryGetValue(job.Id, out var vm) && vm.TryMarkPending())
            Dispatcher.UIThread.Post(vm.Refresh, DispatcherPriority.Background);
    }

    private void OnJobFinished(object? sender, ConversionJob job)
    {
        var entry = HistoryEntry.From(job);
        if (string.IsNullOrWhiteSpace(job.Preset.Name) && job.Preset.NameKey is { } key && _loc[key] == job.PresetDisplayName)
            entry.PresetNameKey = key;
        entry.WatchRuleId = _watchJobs.GetValueOrDefault(job.Id);
        try
        {
            _store.AddHistory(entry);
        }
        catch (Exception ex)
        {
            // Another program holds history.json or the disk is full: the conversion itself is done, and whoever waits
            // for it (the toast, the clipboard, a watch folder) still has to hear so.
            _log?.LogWarning(ex, "Could not save the history of job {Job}", job.Id);
        }
        if (_waiting.TryGetValue(job.Id, out var waiting))
            waiting.TrySetResult(job);
        var toClipboard = _clipboardJobs.TryRemove(job.Id, out _);
        Dispatcher.UIThread.Post(() =>
        {
            if (toClipboard)
                CopyResults(job);
            if (entry.WatchRuleId is null)
                UserJobFinished?.Invoke(this, EventArgs.Empty);
            if (!_byId.TryGetValue(job.Id, out var vm))
                return;
            vm.Refresh();
            FinishToast(vm);
        });
    }

    private void FinishToast(JobViewModel vm)
    {
        var keep = vm.HasErrors ? KeepErrors : KeepSuccess;
        if (_toastLifetime.Finished(vm, keep, _visibleToasts.Contains(vm) || !ToastJobs.Contains(vm)) &&
            !vm.HasErrors && CountSuccess(vm.Job))
            _feedbackAfterDismiss.Add(vm);
    }

    /// <summary>
    /// Puts what a clipboard shortcut's job made on the clipboard, in place of what it was made from. A cancelled job,
    /// or one that made nothing, leaves the clipboard alone. A partly failed job still puts its outputs on the
    /// clipboard; the log carries the failed count, so it shows why fewer files are pasted than were copied. UI thread.
    /// </summary>
    internal void CopyResults(ConversionJob job)
    {
        if (job.State == JobState.Cancelled)
            return;
        var failed = job.Files.Count(f => f.State == FileState.Failed);
        var outputs = job.Outputs.Where(File.Exists).Distinct(StringComparer.Ordinal).ToList();
        if (outputs.Count == 0)
        {
            if (failed > 0)
                _log?.LogInformation("The clipboard job made nothing to put on the clipboard; {Failed} file(s) failed", failed);
            return;
        }
        if (!_platform.CopyToClipboard(outputs))
            _log?.LogWarning("Could not put {Count} converted file(s) on the clipboard; {Failed} file(s) failed", outputs.Count, failed);
        else
            _log?.LogInformation("Put {Count} converted file(s) on the clipboard; {Failed} file(s) failed", outputs.Count, failed);
    }

    /// <summary>Counts a fully successful conversion; true when the feedback card is due now (only once).</summary>
    private bool CountSuccess(ConversionJob job)
    {
        var settings = _store.Settings;
        if (settings.FeedbackPromptShown || job.Files.Count == 0 || job.Files.Any(f => f.State != FileState.Done))
            return false;
        settings.SuccessfulConversions++;
        settings.FeedbackPromptShown = settings.SuccessfulConversions >= FeedbackAfterConversions;
        _store.SaveSettings();
        return settings.FeedbackPromptShown;
    }

    private void Remove(JobViewModel vm)
    {
        _toastLifetime.Forget(vm);
        _visibleToasts.Remove(vm);
        Jobs.Remove(vm);
        ToastJobs.Remove(vm);
        _byId.TryRemove(vm.Job.Id, out _);
        _watchJobs.TryRemove(vm.Job.Id, out _);
        _clipboardJobs.TryRemove(vm.Job.Id, out _);
        if (_feedbackAfterDismiss.Remove(vm))
            DispatcherTimer.RunOnce(() => FeedbackDue?.Invoke(this, EventArgs.Empty), TimeSpan.FromSeconds(1));
    }
}
