// Home: drop zone, interrupted batches, and recent conversions.

using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Globalization;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Filee.App.Services;
using Filee.Core.Conversion;
using Filee.Core.Formats;
using Filee.Core.History;
using Filee.Core.Localization;
using Filee.Core.Platform;
using Filee.Core.Settings;

namespace Filee.App.ViewModels.Pages;

public sealed partial class HistoryItemViewModel : ObservableObject
{
    private readonly HistoryEntry _entry;
    private readonly ILocalizer _loc;
    private readonly IPlatformServices _platform;
    private readonly ConversionService? _conversions;
    private readonly UserDataStore? _store;

    /// <summary>The first output still on disk (the one the buttons open), or null.</summary>
    private readonly string? _output;

    public HistoryItemViewModel(HistoryEntry entry, ILocalizer loc, IPlatformServices platform, ConversionService? conversions = null,
        UserDataStore? store = null)
    {
        _entry = entry;
        _loc = loc;
        _platform = platform;
        _conversions = conversions;
        _store = store;
        Title = NameOf(entry, loc);
        Subtitle = entry.Sources.Count == 1 ? Path.GetFileName(entry.Sources[0]) : loc.Format("home.files", entry.Sources.Count);
        Time = entry.FinishedAt.Date == DateTime.Today ? entry.FinishedAt.ToString("t") : entry.FinishedAt.ToString("d");
        Failures = entry.Failures.Count > 0
            ? entry.Failures.Select(f => new FailureItem(Path.GetFileName(f.Source), FailureText.Reason(loc, f.ErrorKey, f.ErrorDetail))).ToList()
            : entry.Errors.Select(line => FailureText.FromLegacy(loc, line)).ToList();
        HasErrors = Failures.Count > 0 || entry.State == JobState.Failed;
        FailureSummary = loc.Format("home.failed_files", Failures.Count);
        _output = entry.Outputs.FirstOrDefault(ConversionService.Exists);
        HasOutputs = _output is not null;
        // Only a file of a format Filee knows is opened (never a program a changed history could point to, though Filee
        // reads the icon of one); an output folder ("Extract") opens in the file manager.
        CanOpen = _output is not null && (FormatRegistry.Detect(_output) is not null && !FormatRegistry.IsProgram(_output)
                                          || Directory.Exists(_output));
        CanOpenWith = CanOpen && platform.SupportsOpenWith && !Directory.Exists(_output!);

        // The card shows the result: its picture when it is one, else its format. A job without results shows a source.
        var shown = _output ?? entry.Outputs.FirstOrDefault() ?? entry.Sources.FirstOrDefault();
        var extension = shown is null ? "" : Path.GetExtension(shown).TrimStart('.').ToUpperInvariant();
        FormatBadge = extension.Length > 4 ? extension[..4] : extension;
        var picture = _output ?? entry.Sources.FirstOrDefault(s => HistoryThumbnails.CanShow(s) && ConversionService.Exists(s));
        ThumbnailSource = picture is not null && HistoryThumbnails.CanShow(picture) ? picture : null;
        // Only entries that remember their preset (Filee 1.8 and later) and still have a failed file that preset can
        // convert.
        CanRetry = conversions is not null && entry.Preset is not null
                   && entry.Failures.Any(f => !f.FailsAgainAsItWas && ConversionService.Exists(f.Source));
        CanUndo = store is not null && UndoLeft();
        UndoneText = entry.Undone ? loc[entry.OriginalsInTrash ? "home.undone_original" : "home.undone"] : "";
    }

    /// <summary>The preset's name in the language Filee is in now when it is a built-in one, else as it was saved.</summary>
    internal static string NameOf(HistoryEntry entry, ILocalizer loc) =>
        entry.PresetNameKey is { } key && loc[key] is var name && name != key ? name : entry.PresetName;

    /// <summary>
    /// Undo (#553) is offered while the results not moved yet are all as the job left them, so a file changed since is
    /// never moved; after an Undo that stopped half-way, for the ones it didn't get to.
    /// </summary>
    private bool UndoLeft() =>
        !_entry.Undone && _entry.Undoable.Where(o => !o.Trashed).ToList() is { Count: > 0 } left && left.All(o => o.Unchanged());

    public string Title { get; }
    public string Subtitle { get; }
    public string Time { get; }
    public bool HasErrors { get; }
    public bool HasOutputs { get; }

    /// <summary>"Open file": the output is a file of a format Filee knows, or an output folder.</summary>
    public bool CanOpen { get; }

    /// <summary>"Open with": an output file, on a system with an "Open with" dialog.</summary>
    public bool CanOpenWith { get; }

    /// <summary>The picture the card shows, loaded in the background (<see cref="HomePageViewModel"/>); null until then.</summary>
    internal string? ThumbnailSource { get; }

    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasThumbnail))] private Bitmap? _thumbnail;

    public bool HasThumbnail => Thumbnail is not null;

    /// <summary>The result's extension ("PNG"), shown when there is no picture; empty when it has none.</summary>
    public string FormatBadge { get; }

    public bool HasFormatBadge => FormatBadge.Length > 0;

    /// <summary>The files that failed and why.</summary>
    public IReadOnlyList<FailureItem> Failures { get; }

    public bool HasFailures => Failures.Count > 0;

    /// <summary>"2 files failed": the button that shows the list.</summary>
    public string FailureSummary { get; }

    public bool CanRetry { get; }

    [ObservableProperty] private bool _showFailures;

    [RelayCommand]
    private void ToggleFailures() => ShowFailures = !ShowFailures;

    /// <summary>Converts the failed files again the way the job ran them; progress shows in the toast.</summary>
    [RelayCommand]
    private void Retry()
    {
        if (_conversions is not null && _entry.Preset is not null)
            _conversions.Retry(_entry.Failures.Where(f => !f.FailsAgainAsItWas).Select(f => f.Source), _entry.Preset,
                _entry.WatchRuleId);
    }

    [ObservableProperty] private bool _canUndo;

    /// <summary>"Undone: the results are in the Recycle Bin / Trash", or empty.</summary>
    public string UndoneText { get; }

    public bool IsUndone => UndoneText.Length > 0;

    /// <summary>Why a result couldn't be moved to the Recycle Bin / Trash, or empty.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasUndoError))] private string _undoError = "";

    public bool HasUndoError => UndoError.Length > 0;

    /// <summary>
    /// Moves the job's results to the Recycle Bin / Trash, off the UI thread (Windows' Recycle Bin takes a moment per
    /// file); the button is disabled meanwhile. Every result is checked first, so a changed one stops it with nothing
    /// moved. Each result moved is saved as such, so an Undo the Trash stops half-way can be tried again for the rest.
    /// "Replace the original" sent the originals there already: they stay, and the card says so.
    /// </summary>
    [RelayCommand]
    private async Task UndoAsync()
    {
        if (!CanUndo || _store is null)
            return;
        UndoError = "";
        var left = _entry.Undoable.Where(o => !o.Trashed).ToList();
        if (left.FirstOrDefault(o => !o.Unchanged()) is { } changed)
        {
            Refused(changed, new TrashRefusal("trash.changed"));
            return;
        }
        var refused = await Task.Run(() =>
        {
            foreach (var output in left)
            {
                if (_platform.MoveToTrash(output.Path) is { } refusal)
                    return (output, refusal);
                output.Trashed = true;
            }
            return default((HistoryOutput, TrashRefusal)?);
        });
        if (refused is { } stop)
        {
            _store.SaveHistory(notify: false); // the moved ones stay moved; this card says why it stopped
            Refused(stop.Item1, stop.Item2);
            return;
        }
        _entry.Undone = true;
        _store.SaveHistory();
    }

    private void Refused(HistoryOutput output, TrashRefusal refusal)
    {
        UndoError = _loc.Format("home.undo_failed", Path.GetFileName(output.Path), _loc[refusal.ReasonKey]);
        CanUndo = UndoLeft();
    }

    /// <summary>
    /// The card's X: drops this conversion from the history. Its results and sources stay where they are; only the entry
    /// is forgotten (Clear drops them all). The list is rebuilt from the store's change notification.
    /// </summary>
    [RelayCommand]
    private void RemoveFromHistory() => _store?.RemoveHistory(_entry);

    [RelayCommand]
    private void OpenFolder()
    {
        // An output may be a folder ("Extract"): revealing it opens the extracted files.
        if (_output is not null && ConversionService.Exists(_output))
            _platform.RevealInFileManager(_output);
    }

    [RelayCommand]
    private void OpenFile()
    {
        if (CanOpen && ConversionService.Exists(_output!))
            _platform.OpenFile(_output!);
    }

    [RelayCommand]
    private void OpenWith()
    {
        if (CanOpenWith && File.Exists(_output))
            _platform.OpenWith(_output!);
    }
}

public sealed partial class HomePageViewModel : ObservableObject, IDisposable
{
    private readonly UserDataStore _store;
    private readonly ILocalizer _loc;
    private readonly IPlatformServices _platform;
    private readonly Services.Triggers.TriggerService? _triggers;
    private readonly ConversionService? _conversions;
    private readonly ElevationService? _elevation;
    private readonly StagedFiles _staged;
    private bool _disposed;
    private int _recoveryLoadVersion;

    public HomePageViewModel(UserDataStore store, ILocalizer loc, IPlatformServices platform, StagedFiles staged,
        Services.Triggers.TriggerService? triggers = null,
        ConversionService? conversions = null, ElevationService? elevation = null)
    {
        _store = store;
        _loc = loc;
        _platform = platform;
        _staged = staged;
        _triggers = triggers;
        _conversions = conversions;
        _elevation = elevation;
        if (triggers is not null)
            triggers.StatusChanged += OnTriggerStatusChanged;
        if (elevation is not null)
            elevation.PropertyChanged += OnElevationChanged;
        var drag = store.Settings.Triggers.FirstOrDefault(t => t.Enabled && t.Kind == TriggerKind.Drag);
        DropHint = loc.Format(OperatingSystem.IsMacOS() ? "home.drop_hint_macos" : OperatingSystem.IsLinux() ? "home.drop_hint_linux" : "home.drop_hint", drag is null ? "—" : GestureText.Modifiers(drag.Modifiers));
        store.HistoryChanged += OnHistoryChanged;
        store.SettingsChanged += OnSettingsChanged;
        // The queue outlives this page (it is the service's), so these are unsubscribed in Dispose.
        Queue.CollectionChanged += OnQueueChanged;
        _staged.PropertyChanged += OnStagedChanged;
        Reload();
        RefreshRecovery();
    }

    private void OnQueueChanged(object? sender, NotifyCollectionChangedEventArgs e) => OnPropertyChanged(nameof(HasQueue));

    private void OnStagedChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(StagedFiles.Error))
            return;
        OnPropertyChanged(nameof(QueueError));
        OnPropertyChanged(nameof(HasQueueError));
    }

    private void OnHistoryChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(() =>
    {
        if (_disposed)
            return;
        Reload();
        RefreshRecovery();
    });

    private void OnSettingsChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(RefreshRecovery);

    public void Dispose()
    {
        _disposed = true;
        _thumbnails?.Cancel();
        _store.HistoryChanged -= OnHistoryChanged;
        _store.SettingsChanged -= OnSettingsChanged;
        Queue.CollectionChanged -= OnQueueChanged;
        _staged.PropertyChanged -= OnStagedChanged;
        if (_triggers is not null)
            _triggers.StatusChanged -= OnTriggerStatusChanged;
        if (_elevation is not null)
            _elevation.PropertyChanged -= OnElevationChanged;
    }

    private void OnTriggerStatusChanged(object? sender, EventArgs e) => OnPropertyChanged(nameof(NeedsAccessibility));

    private void OnElevationChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) =>
        OnPropertyChanged(nameof(ElevationRestartFailed));

    /// <summary>
    /// Windows: Filee runs as administrator while Explorer doesn't, so drops, the Explorer menu and the shortcut can't
    /// reach it (the warning above the drop zone).
    /// </summary>
    public bool IsElevated => _elevation?.ShellCannotReachFilee == true;

    /// <summary>The restart button didn't work: the warning says what to do instead.</summary>
    public bool ElevationRestartFailed => _elevation?.RestartFailed == true;

    [RelayCommand]
    private void RestartWithoutAdministratorRights() => _elevation?.RestartWithoutAdministratorRights();

    /// <summary>macOS: gestures wait for the Accessibility permission (the reminder above the drop zone).</summary>
    public bool NeedsAccessibility => _triggers?.NeedsPermission == true;

    [RelayCommand]
    private void OpenAccessibility()
    {
        if (OperatingSystem.IsMacOS() && _platform is Filee.Platform.MacOS.MacOSPlatformServices mac)
            mac.OpenAccessibilitySettings();
    }

    public string DropHint { get; }

    /// <summary>
    /// The files waiting to be converted together, in the order they are converted or merged in. The list is kept by
    /// <see cref="StagedFiles"/> for the whole session, so it survives a change of page or language.
    /// </summary>
    public ObservableCollection<StagedFileViewModel> Queue => _staged.Cards;

    public bool HasQueue => Queue.Count > 0;

    /// <summary>Why the last conversion of the list failed, naming its files; empty otherwise.</summary>
    public string QueueError => _staged.Error;

    public bool HasQueueError => QueueError.Length > 0;

    /// <summary>The queued files' paths in the order they are converted.</summary>
    public IReadOnlyList<string> QueuedPaths => _staged.Paths;

    /// <summary>Adds dropped or picked files to the end of the list.</summary>
    public void AddToQueue(IEnumerable<string> paths) => _staged.Add(paths);

    /// <summary>Moves a queued file, from the user dragging its card.</summary>
    public void MoveQueued(int from, int to) => _staged.Move(from, to);

    /// <summary>The card's X: takes its file out of the list.</summary>
    internal void RemoveFromQueue(StagedFileViewModel card) => _staged.Remove(card);

    /// <summary>A click on a card selects it (only that one); the Delete key takes the selected file out of the list.</summary>
    public void SelectQueued(int index)
    {
        for (var i = 0; i < Queue.Count; i++)
            Queue[i].IsSelected = i == index;
    }

    /// <summary>The left arrow: the card on its left (on the right, in a right-to-left language).</summary>
    [RelayCommand]
    private void SelectLeft() => SelectNeighbour(CultureInfo.CurrentUICulture.TextInfo.IsRightToLeft ? 1 : -1);

    /// <summary>The right arrow: the card on its right (on the left, in a right-to-left language).</summary>
    [RelayCommand]
    private void SelectRight() => SelectNeighbour(CultureInfo.CurrentUICulture.TextInfo.IsRightToLeft ? -1 : 1);

    /// <summary>The Delete key: takes the selected file out of the list.</summary>
    [RelayCommand]
    private void DeleteSelected() => RemoveSelectedQueued();

    /// <summary>The left and right arrows: the selection moves to the neighbouring card.</summary>
    public void SelectNeighbour(int delta)
    {
        if (Queue.Count == 0)
            return;
        var index = Queue.ToList().FindIndex(card => card.IsSelected);
        SelectQueued(Math.Clamp(index < 0 ? 0 : index + delta, 0, Queue.Count - 1));
    }

    /// <summary>Alt+Up / Alt+Down: the selected card moves one place earlier or later, and stays selected.</summary>
    public void MoveSelectedQueued(int delta)
    {
        var index = Queue.ToList().FindIndex(card => card.IsSelected);
        if (index < 0 || index + delta < 0 || index + delta >= Queue.Count)
            return;
        MoveQueued(index, index + delta);
    }

    /// <summary>The Delete key: takes the selected file out of the list, if one is selected.</summary>
    public void RemoveSelectedQueued()
    {
        var index = Queue.ToList().FindIndex(card => card.IsSelected);
        if (index < 0)
            return;
        RemoveFromQueue(Queue[index]);
        // The card that takes its place is selected, as in the merge window (the last one when it was the last).
        if (Queue.Count > 0)
            SelectQueued(Math.Min(index, Queue.Count - 1));
    }

    /// <summary>
    /// The list was sent to the donut: its files leave the list when the conversion the donut starts completes. A
    /// cancelled donut keeps them; a failed conversion keeps them and names the files that failed.
    /// </summary>
    public void MarkSentToDonut() => _staged.MarkSent([.. Queue]);

    /// <summary>The donut started a conversion: it is the one whose outcome empties the list.</summary>
    internal void ConversionStarted(ConversionJob job) => _staged.ConversionStarted(job);

    /// <summary>Empties the list: the "Clear list" button.</summary>
    [RelayCommand]
    public void ClearQueue() => _staged.Clear();

    /// <summary>The error notice's X: closes it.</summary>
    [RelayCommand]
    private void DismissQueueError() => _staged.Error = "";

    /// <summary>The saved batches that Home can offer to resume or dismiss.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasRecovery))]
    private IReadOnlyList<InterruptedBatchViewModel> _interruptedBatches = [];

    /// <summary>Whether the recovery section has a batch or action feedback to show.</summary>
    public bool HasRecovery => InterruptedBatches.Count > 0 || RecoveryError.Length > 0;

    [ObservableProperty] private bool _recoveryBusy;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasRecovery)), NotifyPropertyChangedFor(nameof(HasRecoveryError))]
    private string _recoveryError = "";

    /// <summary>Whether a failed recovery action needs a message.</summary>
    public bool HasRecoveryError => RecoveryError.Length > 0;

    /// <summary>The current recovery refresh, also awaited by the headless page tests.</summary>
    internal Task RecoveryLoaded { get; private set; } = Task.CompletedTask;

    private void RefreshRecovery() => RecoveryLoaded = LoadRecoveryAsync();

    private async Task LoadRecoveryAsync()
    {
        if (_disposed || _conversions is null)
            return;

        var version = ++_recoveryLoadVersion;
        if (!_store.Settings.KeepHistory)
        {
            InterruptedBatches = [];
            RecoveryError = "";
            return;
        }

        var batches = await _conversions.ReadInterruptedBatchesAsync();
        if (_disposed || version != _recoveryLoadVersion || !_store.Settings.KeepHistory)
            return;

        var expanded = InterruptedBatches.Where(batch => batch.ShowDetails).Select(batch => batch.Id).ToHashSet();
        InterruptedBatches = batches.Select(batch => new InterruptedBatchViewModel(batch, _loc, expanded.Contains(batch.Id))).ToArray();
    }

    [RelayCommand]
    private Task ResumeBatchAsync(InterruptedBatchViewModel batch) =>
        RunRecoveryActionAsync(batch, resume: true);

    [RelayCommand]
    private Task DismissBatchAsync(InterruptedBatchViewModel batch) =>
        RunRecoveryActionAsync(batch, resume: false);

    private async Task RunRecoveryActionAsync(InterruptedBatchViewModel batch, bool resume)
    {
        if (_disposed || _conversions is null || RecoveryBusy || !InterruptedBatches.Contains(batch) || resume && !batch.CanResume)
            return;

        RecoveryBusy = true;
        RecoveryError = "";
        try
        {
            var succeeded = resume
                ? await _conversions.ResumeBatchAsync(batch.Id)
                : await _conversions.DismissBatchAsync(batch.Id);
            if (_disposed)
                return;

            if (succeeded)
                InterruptedBatches = InterruptedBatches.Where(item => item.Id != batch.Id).ToArray();
            else if (_store.Settings.KeepHistory)
                RecoveryError = _loc["home.recovery_action_failed"];

            RefreshRecovery();
            await RecoveryLoaded;
        }
        finally
        {
            RecoveryBusy = false;
        }
    }

    /// <summary>How many conversions the page lists: the newest, or the newest that match the search.</summary>
    internal const int Shown = 40;

    /// <summary>The conversions listed (each looks for its outputs on disk, so only <see cref="Shown"/> of them).</summary>
    public ObservableCollection<HistoryItemViewModel> History { get; } = [];

    /// <summary>
    /// What was typed in the search box: the list shows the conversions whose preset or a source file name contains
    /// it, from the whole history (<see cref="AppSettings.HistoryLimit"/>), not just the ones listed without it.
    /// </summary>
    [ObservableProperty] private string _search = "";

    partial void OnSearchChanged(string value) => Reload();

    /// <summary>No history at all: no search box, and the hint that converted files show up here.</summary>
    [ObservableProperty] private bool _isEmpty;

    /// <summary>A search that matches nothing.</summary>
    [ObservableProperty] private bool _noMatches;

    private void Reload()
    {
        var query = Search.Trim();
        // The entries are picked first, then built: building one looks for its outputs on disk.
        var history = _store.HistorySnapshot();
        var entries = history
            .Where(entry => query.Length == 0 || Matches(entry, query, _loc))
            .Take(Shown)
            .ToList();
        History.Clear();
        foreach (var entry in entries)
            History.Add(new HistoryItemViewModel(entry, _loc, _platform, _conversions, _store));
        IsEmpty = history.Count == 0;
        NoMatches = !IsEmpty && History.Count == 0;
        LoadThumbnails();
    }

    private CancellationTokenSource? _thumbnails;

    /// <summary>The task loading the thumbnails of the conversions listed (tests wait for it).</summary>
    internal Task ThumbnailsLoaded { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// Shows the thumbnails made before at once, then reads the pictures one after another off the UI thread (a
    /// changed file gets a new one). A new list (a search, a new conversion) stops the old one.
    /// </summary>
    private void LoadThumbnails()
    {
        _thumbnails?.Cancel();
        var items = History.Where(item => item.ThumbnailSource is not null).ToList();
        foreach (var item in items)
            item.Thumbnail = HistoryThumbnails.Cached(item.ThumbnailSource!);
        if (items.Count == 0)
        {
            ThumbnailsLoaded = Task.CompletedTask;
            return;
        }

        var cancel = _thumbnails = new CancellationTokenSource();
        var token = cancel.Token;
        ThumbnailsLoaded = Task.Run(() =>
        {
            foreach (var item in items)
            {
                if (token.IsCancellationRequested)
                    return;
                var bitmap = HistoryThumbnails.Load(item.ThumbnailSource!);
                Dispatcher.UIThread.Post(() =>
                {
                    if (!token.IsCancellationRequested)
                        item.Thumbnail = bitmap;
                });
            }
        }, token);
    }

    private static bool Matches(HistoryEntry entry, string query, ILocalizer loc)
    {
        return Contains(HistoryItemViewModel.NameOf(entry, loc)) || Contains(entry.PresetName) || entry.Sources.Any(source => Contains(Path.GetFileName(source)));

        bool Contains(string? text) => text?.Contains(query, StringComparison.CurrentCultureIgnoreCase) == true;
    }

    [RelayCommand]
    private void ClearHistory()
    {
        Search = "";
        _store.ClearHistory();
        Reload();
    }
}
