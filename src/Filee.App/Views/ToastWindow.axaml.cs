// Readable, copyable progress cards, bounded by their display's working area, that fold into one line on request.

using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Filee.App.Controls;
using Filee.App.Services;
using Filee.App.ViewModels;
using Filee.Core.Conversion;
using Filee.Core.Localization;

namespace Filee.App.Views;

/// <summary>Bottom-right progress stack. Visible exactly while ConversionService.ToastJobs is non-empty.</summary>
public partial class ToastWindow : Window
{
    private const int ScreenMargin = 12;
    private PixelRect? _area;
    private double _scaling = 1;
    private readonly ObservableCollection<object> _orderedJobs = [];
    private readonly HashSet<object> _presented = [];
    private bool _folded;

    public ToastWindow()
    {
        InitializeComponent();
        Jobs.ItemsSource = _orderedJobs;
        Motion.Track(this);
        SizeChanged += (_, _) => AnchorBottomRight();
        Opened += (_, _) => PlaceBottomRight();
        ScalingChanged += (_, _) => PlaceBottomRight();
        Screens.Changed += OnScreensChanged;
        LayoutUpdated += OnLayoutUpdated;
        AppHost.Get<ILocalizer>().LanguageChanged += OnLanguageChanged;
    }

    private ConversionService? _service;

    private void OnScreensChanged(object? sender, EventArgs e) => PlaceBottomRight();

    private async void OnCopyNotification(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: JobViewModel job } button || Clipboard is not { } clipboard) return;
        var original = button.Content;
        button.IsEnabled = false;
        try
        {
            await clipboard.SetTextAsync(job.NotificationText);
            var copied = AppHost.Get<ILocalizer>()["toast.copied"];
            button.Content = new TextBlock { Text = copied };
            AutomationProperties.SetName(button, copied);
            await Task.Delay(1500);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceWarning($"Copying a notification failed: {ex.Message}");
        }
        finally
        {
            button.Content = original;
            AutomationProperties.SetName(button, AppHost.Get<ILocalizer>()["toast.copy"]);
            button.IsEnabled = true;
        }
    }

    private async void OnRequestFormat(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is JobViewModel { CanRequestFormat: true } job)
            await Launcher.LaunchUriAsync(FormatRequest.Url(job.UnknownExtensions));
    }

    private async void OnGetFonts(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is not JobViewModel { CanGetFonts: true } job)
            return;
        if (job.MissingFonts.Select(FontSources.Url).FirstOrDefault(uri => uri is not null) is { } source)
            await Launcher.LaunchUriAsync(source);
    }
    private bool _closed;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_service is not null)
        {
            foreach (var card in _presented) SetVisible(card, false);
            _service.ToastJobs.CollectionChanged -= OnCardsChanged;
            _service.CodeNotices.CollectionChanged -= OnCardsChanged;
        }
        _presented.Clear();
        foreach (var job in _orderedJobs.OfType<JobViewModel>()) job.PropertyChanged -= OnJobPropertyChanged;
        _orderedJobs.Clear();
        if (_folded) SetFolded(false);
        _service = DataContext as ConversionService;
        if (_service is not null)
        {
            _service.ToastJobs.CollectionChanged += OnCardsChanged;
            _service.CodeNotices.CollectionChanged += OnCardsChanged;
        }
        Dispatcher.UIThread.Post(UpdateVisibility);
    }

    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        Screens.Changed -= OnScreensChanged;
        AppHost.Get<ILocalizer>().LanguageChanged -= OnLanguageChanged;
        if (_service is not null)
        {
            foreach (var card in _presented) SetVisible(card, false);
            _service.ToastJobs.CollectionChanged -= OnCardsChanged;
            _service.CodeNotices.CollectionChanged -= OnCardsChanged;
        }
        foreach (var job in _orderedJobs.OfType<JobViewModel>()) job.PropertyChanged -= OnJobPropertyChanged;
        base.OnClosed(e);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != IsVisibleProperty) return;
        // Shown again after a Hide(): folded, no layout pass reports the clean finished jobs, so they are counted here.
        if (IsVisible) { UpdateFolded(); return; }
        if (_service is not { } service) return;
        foreach (var card in _presented) SetVisible(card, false);
        _presented.Clear();
    }

    // The counts are formatted here, not bound, so a new language rewrites them.
    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        UpdateFolded();
        foreach (var notice in _service?.CodeNotices ?? [])
            notice.RefreshLanguage();
        // Only the text: which cards are seen stays with the layout pass, which may not have run since an unfold.
        if (!_folded && Jobs.ItemsPanelRoot is ToastStackPanel panel) ShowQueueCount(panel.PendingCount);
    }

    // After the change: showing the window inside CollectionChanged built the list with the new job already in it, and
    // the list then added it again, so one job had two cards (issue #60).
    private void OnCardsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        // At once: the posted update may already see the next batch's first card, which starts unfolded.
        if (_folded && _service is { ToastJobs.Count: 0, CodeNotices.Count: 0 }) SetFolded(false);
        Dispatcher.UIThread.Post(UpdateVisibility);
    }

    private void UpdateVisibility()
    {
        if (_closed || _service is not { } service)
            return;
        // ToastJobs is newest first, so Reverse gives arrival order; CodeNotices is newest first too.
        var wanted = service.CodeNotices.Reverse().Cast<object>().Concat(service.ToastJobs.Reverse()).ToHashSet();
        foreach (var card in _orderedJobs.Where(card => !wanted.Contains(card)).ToList())
        {
            if (card is JobViewModel job) job.PropertyChanged -= OnJobPropertyChanged;
            _orderedJobs.Remove(card);
        }
        foreach (var card in wanted.Where(card => !_orderedJobs.Contains(card)))
        {
            if (card is JobViewModel job) job.PropertyChanged += OnJobPropertyChanged;
            _orderedJobs.Add(card);
        }
        // Newest first: code result cards come before the conversion cards already in the stack.
        var index = 0;
        foreach (var card in wanted)
        {
            var at = _orderedJobs.IndexOf(card);
            if (at >= 0 && at != index)
                _orderedJobs.Move(at, index);
            index++;
        }
        var count = wanted.Count;
        if (count > 0 && !IsVisible)
        {
            Show();
            PlaceBottomRight();
        }
        else if (count == 0 && IsVisible)
        {
            Hide();
            OnLayoutUpdated(this, EventArgs.Empty);
        }
        // Folded, a card coming or going changes no layout, so the line is counted here.
        UpdateFolded();
    }

    private void OnJobPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        // Posted, so a job is judged after its whole Refresh: Refresh sets IsRunning before HasErrors, and
        // ConversionService.OnJobFinished starts the dismissal time of a job reported visible by then. One finishing
        // Refresh may post the update twice (IsRunning, then HasErrors); harmless, as the update is idempotent.
        if (_folded && e.PropertyName is nameof(JobViewModel.IsRunning) or nameof(JobViewModel.HasErrors))
            Dispatcher.UIThread.Post(UpdateFolded);
    }

    private void OnFold(object? sender, RoutedEventArgs e) => SetFolded(!_folded);

    /// <summary>Folds the cards into the line under them, or shows them again (issue #1522).</summary>
    private void SetFolded(bool folded)
    {
        _folded = folded;
        Classes.Set("folded", folded);
        if (folded)
        {
            SetText(QueueCount, null);
            UpdateFolded();
            return;
        }
        // Unfolded, the next layout pass shows the waiting count, restores the footer's visibility (hidden again below
        // two cards) and reports the cards it admits. Until then no card is seen, so a card left waiting spends no time.
        if (_service is { } service) Present(service, []);
        SetText(RunningCount, null);
        SetText(FailedCount, null);
        SetText(FoldedStatus, null);
    }

    /// <summary>
    /// Counts the jobs still running and those that failed. Only jobs that finished without failing count as seen, so
    /// they leave after their few seconds; failed ones keep their time for when their card is shown again.
    /// </summary>
    private void UpdateFolded()
    {
        if (_closed || !_folded || _service is not { } service) return;
        var loc = AppHost.Get<ILocalizer>();
        var running = _orderedJobs.OfType<JobViewModel>().Count(job => job.IsRunning);
        var failed = _orderedJobs.OfType<JobViewModel>().Count(HasFailed);
        QueueFooter.IsVisible = true;
        SetText(RunningCount, running > 0 ? loc.Format("toast.running", running) : null);
        SetText(FailedCount, failed > 0 ? loc.Format("toast.failed_count", failed) : null);
        var jobs = _orderedJobs.OfType<JobViewModel>().ToList();
        var cancelled = jobs.Count > 0 && jobs.All(job => job.Job.State == JobState.Cancelled);
        SetText(FoldedStatus, running + failed > 0 ? null : loc[cancelled ? "toast.cancelled" : "toast.done"]);
        Present(service, _orderedJobs.Where(card => card is not JobViewModel job || (!job.IsRunning && !HasFailed(job))));
    }

    // A job can fail with no file marked failed (JobQueue's catch-all), so HasErrors alone would read it as clean.
    // On purpose, folded only: unfolded, ConversionService still gives such a card the clean 5 s, as before #1522.
    private static bool HasFailed(JobViewModel job) =>
        !job.IsRunning && (job.HasErrors || job.Job.State == JobState.Failed);

    private void OnLayoutUpdated(object? sender, EventArgs e)
    {
        if (_closed || _folded || _service is not { } service || Jobs.ItemsPanelRoot is not ToastStackPanel panel) return;
        var height = Math.Max(1, MaxHeight - Jobs.Margin.Top - Jobs.Margin.Bottom);
        if (panel.AvailableHeight != height) { panel.AvailableHeight = height; return; }
        ShowQueueCount(panel.PendingCount);
        QueueFooter.IsVisible = panel.HasFooter;
        Present(service, _orderedJobs.Take(panel.VisibleCount));
    }

    /// <summary>Tells the service which cards are seen: only they spend their dismissal time.</summary>
    private void Present(ConversionService service, IEnumerable<object> seen)
    {
        var visible = IsVisible ? seen.ToHashSet() : [];
        foreach (var card in _presented.Except(visible).ToList()) { SetVisible(card, false); _presented.Remove(card); }
        foreach (var card in visible.Except(_presented).ToList()) { SetVisible(card, true); _presented.Add(card); }
    }

    private void SetVisible(object card, bool visible)
    {
        if (_service is not { } service)
            return;
        if (card is JobViewModel job)
            service.SetToastVisible(job, visible);
        else if (card is CodesNotice notice)
            service.SetCodeNoticeVisible(notice, visible);
    }

    private void ShowQueueCount(int count) =>
        SetText(QueueCount, count == 0 ? null : AppHost.Get<ILocalizer>().Format("toast.more", count));

    private static void SetText(TextBlock block, string? text)
    {
        block.Text = text;
        block.IsVisible = text is not null;
    }

    private void PlaceBottomRight()
    {
        var screen = Screens.ScreenFromWindow(this) ?? Screens.Primary;
        if (screen is null)
            return;
        FitTo(screen.WorkingArea, screen.Scaling);
    }

    /// <summary>Caps the stack in logical pixels and anchors it inside the display, including its taskbar.</summary>
    internal void FitTo(PixelRect area, double scaling)
    {
        if (scaling <= 0 || !double.IsFinite(scaling)) return;
        _area = area;
        _scaling = scaling;
        MaxHeight = Math.Max(1, area.Height / scaling - 2 * ScreenMargin);
        if (Jobs.ItemsPanelRoot is ToastStackPanel panel)
            panel.AvailableHeight = Math.Max(1, MaxHeight - Jobs.Margin.Top - Jobs.Margin.Bottom);
        Width = Math.Min(360, Math.Max(1, area.Width / scaling - 2 * ScreenMargin));
        AnchorBottomRight();
    }

    private void AnchorBottomRight()
    {
        if (_area is not { } area) return;
        var margin = (int)Math.Round(ScreenMargin * _scaling);
        var width = (int)Math.Ceiling(Width * _scaling);
        var height = (int)Math.Ceiling(Math.Min(Bounds.Height, MaxHeight) * _scaling);
        Position = new PixelPoint(Math.Max(area.X, area.Right - width - margin), Math.Max(area.Y, area.Bottom - height - margin));
    }
}
