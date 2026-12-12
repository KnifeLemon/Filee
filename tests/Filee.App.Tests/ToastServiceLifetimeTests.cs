// Real JobQueue completion must wait for toast presentation, including handoff from the donut ring.

using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Filee.App.Controls;
using Filee.App.Services;
using Filee.App.Views;
using Filee.Core.Conversion;
using Filee.Core.Localization;
using Filee.Core.Platform;
using Filee.Core.Presets;
using Filee.Core.Settings;
using Filee.Core.Web;

namespace Filee.App.Tests;

[Collection("Toast notification environment")]
public sealed class ToastServiceLifetimeTests
{
    [AvaloniaFact]
    public async Task The_window_arms_only_presented_cards_and_manual_close_promotes_the_next_one()
    {
        TestServices.EnsureInitialized("en");
        AppHost.Get<ThemeService>().Apply(new ThemeSettings { ReduceMotion = true }, "en");
        var root = Directory.CreateTempSubdirectory("filee-toast-window-lifetime-").FullName;
        ToastWindow? window = null;
        try
        {
            await using var queue = new JobQueue(new ConverterCatalog([]));
            var store = new UserDataStore(root);
            store.Load();
            var service = new ConversionService(queue, store, AppHost.Get<ILocalizer>(), AppHost.Get<IPlatformServices>(), new WebDownloader());
            var timers = new List<Pending>();
            service.ScheduleToastDismissal = (action, delay) => { var timer = new Pending(action, delay); timers.Add(timer); return timer; };
            var count = 0;
            var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            queue.JobFinished += (_, _) => { if (Interlocked.Increment(ref count) == 12) finished.TrySetResult(); };
            for (var i = 0; i < 12; i++) service.Start([Path.Combine(root, $"missing-{i}.unknown")], new Preset { TargetFormat = "png" });
            await finished.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(timers);
            var first = service.ToastJobs.Last();
            window = new ToastWindow { DataContext = service };
            Pump();
            window.FitTo(new PixelRect(0, 0, 800, 300), 1);
            Pump();
            var panel = Assert.IsType<ToastStackPanel>(window.FindControl<ItemsControl>("Jobs")!.ItemsPanelRoot);
            Assert.True(panel.PendingCount > 0);
            Assert.Equal(panel.VisibleCount, timers.Count(t => !t.Disposed));
            first.DismissCommand.Execute(null);
            Pump();
            Assert.DoesNotContain(first, service.ToastJobs);
            Assert.Equal(panel.VisibleCount, timers.Count(t => !t.Disposed));
            window.Hide();
            Assert.All(timers, t => Assert.True(t.Disposed));
        }
        finally
        {
            window?.Close();
            AppHost.Get<ThemeService>().Apply(new ThemeSettings(), "en");
            Directory.Delete(root, recursive: true);
        }
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Completed_jobs_wait_for_presentation_and_ring_handoff_pauses_an_existing_timer(bool showInToast)
    {
        TestServices.EnsureInitialized("en");
        var root = Directory.CreateTempSubdirectory("filee-toast-service-").FullName;
        try
        {
            await using var queue = new JobQueue(new ConverterCatalog([]));
            var store = new UserDataStore(root);
            store.Load();
            var service = new ConversionService(queue, store, AppHost.Get<ILocalizer>(), AppHost.Get<IPlatformServices>(), new WebDownloader());
            var scheduled = new List<Pending>();
            service.ScheduleToastDismissal = (action, delay) =>
            {
                var timer = new Pending(action, delay);
                scheduled.Add(timer);
                return timer;
            };
            var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            queue.JobFinished += (_, _) => finished.TrySetResult();
            var job = service.Start([Path.Combine(root, "missing.unknown")], new Preset { TargetFormat = "png" }, showInToast)!;
            await finished.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Dispatcher.UIThread.RunJobs();
            Assert.False(job.IsRunning);
            if (showInToast) Assert.Empty(scheduled);
            else
            {
                Assert.Single(scheduled);
                service.ShowInToast(job);
                Assert.True(scheduled[0].Disposed);
            }
            Assert.Contains(job, service.Jobs);
            service.SetToastVisible(job, true);
            Assert.Equal(showInToast ? 1 : 2, scheduled.Count);
            Assert.InRange(scheduled[^1].Delay.TotalSeconds, 14, 15);
            if (!showInToast)
            {
                scheduled[0].Action();
                Assert.Contains(job, service.Jobs);
            }
            scheduled[^1].Action();
            Assert.DoesNotContain(job, service.Jobs);
            Assert.DoesNotContain(job, service.ToastJobs);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [AvaloniaFact]
    public async Task A_job_that_fails_while_folded_spends_no_time_until_its_card_is_seen()
    {
        await using var batch = await FoldedBatch.StartAsync(fail: true);
        Assert.Equal(["2 running"], ToastNotificationTests.FoldedLine(batch.Window));
        await batch.FinishAsync();
        Assert.Empty(batch.Timers);
        Assert.Equal(["2 failed"], ToastNotificationTests.FoldedLine(batch.Window));
        ToastNotificationTests.Fold(batch.Window);
        Assert.Equal(2, batch.Timers.Count(t => !t.Disposed));
        Assert.All(batch.Timers, t => Assert.Equal(TimeSpan.FromSeconds(15), t.Delay));

        // Folding again pauses the failed cards' time, and unfolding resumes what was left (the exact remainder is
        // ToastLifetimeTests' to check: this service reads the real clock).
        ToastNotificationTests.Fold(batch.Window);
        Assert.All(batch.Timers, t => Assert.True(t.Disposed));
        ToastNotificationTests.Fold(batch.Window);
        var resumed = batch.Timers.Where(t => !t.Disposed).ToList();
        Assert.Equal(2, resumed.Count);
        Assert.All(resumed, t => Assert.True(t.Delay > TimeSpan.Zero && t.Delay <= TimeSpan.FromSeconds(15), $"{t.Delay}"));
    }

    [AvaloniaFact]
    public async Task A_job_failed_without_a_failed_file_counts_as_failed_and_waits_while_folded()
    {
        // As JobQueue's catch-all leaves a job: Failed, with its file never marked.
        await using var batch = await FoldedBatch.StartAsync(fail: true, job =>
        {
            if (job.State == JobState.Failed) job.Files[0].State = FileState.Pending;
        });
        await batch.FinishAsync();
        Assert.All(batch.Service.ToastJobs, job => Assert.False(job.HasErrors));
        Assert.Equal(["2 failed"], ToastNotificationTests.FoldedLine(batch.Window));
        Assert.Empty(batch.Timers);
        ToastNotificationTests.Fold(batch.Window);
        Assert.Equal(2, batch.Timers.Count(t => !t.Disposed));
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_refresh_that_sees_the_end_before_the_finish_callback_starts_only_a_clean_jobs_time(bool fail)
    {
        await using var batch = await FoldedBatch.StartAsync(fail);
        using var ended = new SemaphoreSlim(0);
        using var resume = new SemaphoreSlim(0);
        // Holds each job between its last update and JobFinished, so its background Refresh runs first.
        batch.Queue.JobUpdated += (_, job) =>
        {
            if (job.State is JobState.Queued or JobState.Running) return;
            ended.Release();
            resume.Wait(TimeSpan.FromSeconds(10));
        };
        batch.OpenGate();
        for (var i = 0; i < 2; i++)
        {
            Assert.True(await ended.WaitAsync(TimeSpan.FromSeconds(10)));
            foreach (var job in batch.Service.ToastJobs) job.Refresh();
            Pump();
            // Only the jobs already let through to JobFinished can have their time.
            Assert.Equal(fail ? 0 : i, batch.Timers.Count);
            resume.Release();
        }
        await batch.FinishAsync();
        Assert.Equal(fail ? ["2 failed"] : ["Done"], ToastNotificationTests.FoldedLine(batch.Window));
        if (fail) Assert.Empty(batch.Timers);
        else Assert.All(batch.Timers, t => Assert.Equal(TimeSpan.FromSeconds(5), t.Delay));
        Assert.Equal(fail ? 0 : 2, batch.Timers.Count(t => !t.Disposed));
    }

    [AvaloniaFact]
    public async Task Unfolding_onto_a_small_work_area_pauses_a_clean_job_whose_card_waits()
    {
        await using var batch = await FoldedBatch.StartAsync(fail: false);
        await batch.FinishAsync();
        Assert.Equal(2, batch.Timers.Count(t => !t.Disposed));
        batch.Window.FitTo(new PixelRect(0, 0, 800, 200), 1);
        ToastNotificationTests.Fold(batch.Window);
        var panel = Assert.IsType<ToastStackPanel>(batch.Window.FindControl<ItemsControl>("Jobs")!.ItemsPanelRoot);
        Assert.Equal(1, panel.VisibleCount);
        Assert.Equal(1, panel.PendingCount);
        var running = Assert.Single(batch.Timers, t => !t.Disposed);

        // The admitted card leaves; the waiting one comes up and resumes its own time.
        running.Action();
        Pump();
        var resumed = Assert.Single(batch.Timers.Except([running]), t => !t.Disposed);
        Assert.True(resumed.Delay > TimeSpan.Zero && resumed.Delay <= TimeSpan.FromSeconds(5), $"{resumed.Delay}");
    }

    [AvaloniaFact]
    public async Task Unfolding_pauses_every_card_until_layout_admits_the_ones_that_fit()
    {
        await using var batch = await FoldedBatch.StartAsync(fail: false);
        await batch.FinishAsync();
        batch.Window.FitTo(new PixelRect(0, 0, 800, 200), 1);
        Pump();
        Assert.Equal(2, batch.Timers.Count(t => !t.Disposed));

        // Clicked with no layout pass yet: no card counts as seen, so the one that will wait loses no time, not even
        // when the language changes before layout runs.
        var localization = AppHost.Get<LocalizationService>();
        try
        {
            ToastNotificationTests.FoldButton(batch.Window).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.All(batch.Timers, t => Assert.True(t.Disposed));
            localization.SetLanguage("de");
            Assert.All(batch.Timers, t => Assert.True(t.Disposed));
        }
        finally { localization.SetLanguage("en"); }

        Pump();
        Assert.Single(batch.Timers, t => !t.Disposed);
        Assert.Equal(2, batch.Service.ToastJobs.Count);
    }

    [AvaloniaFact]
    public async Task Showing_the_window_again_while_folded_resumes_the_clean_jobs_time()
    {
        await using var batch = await FoldedBatch.StartAsync(fail: false);
        await batch.FinishAsync();
        batch.Window.Hide();
        Assert.All(batch.Timers, t => Assert.True(t.Disposed));
        batch.Window.Show();
        Pump();
        var resumed = batch.Timers.Where(t => !t.Disposed).ToList();
        Assert.Equal(2, resumed.Count);
        foreach (var timer in resumed) timer.Action();
        Pump();
        Assert.Empty(batch.Service.ToastJobs);
        Assert.False(batch.Window.IsVisible);
    }

    [AvaloniaFact]
    public async Task A_clean_batch_finished_while_folded_leaves_by_itself_and_the_next_one_starts_unfolded()
    {
        await using var batch = await FoldedBatch.StartAsync(fail: false);
        await batch.FinishAsync();
        Assert.Equal(["Done"], ToastNotificationTests.FoldedLine(batch.Window));
        Assert.Equal(2, batch.Timers.Count);
        Assert.All(batch.Timers, t => Assert.Equal(TimeSpan.FromSeconds(5), t.Delay));
        batch.Timers[0].Action();
        Pump();
        Assert.True(batch.Window.IsVisible);
        Assert.Equal(["Done"], ToastNotificationTests.FoldedLine(batch.Window));
        batch.Timers[1].Action();
        Pump();
        Assert.False(batch.Window.IsVisible);

        batch.StartJob();
        Pump();
        AssertUnfolded(batch.Window);
    }

    [AvaloniaFact]
    public async Task A_job_started_before_the_emptied_folded_stack_updates_starts_unfolded()
    {
        await using var batch = await FoldedBatch.StartAsync(fail: false);
        await batch.FinishAsync();
        batch.Timers[0].Action();
        batch.Timers[1].Action();
        batch.StartJob();
        Pump();
        Assert.Single(batch.Service.ToastJobs);
        AssertUnfolded(batch.Window);
    }

    private static void AssertUnfolded(ToastWindow window)
    {
        Assert.True(window.IsVisible);
        Assert.True(window.FindControl<ScrollViewer>("StackScroller")!.IsVisible);
        Assert.False(window.FindControl<Border>("QueueFooter")!.IsVisible);
        Assert.Equal("Fold progress cards", AutomationProperties.GetName(ToastNotificationTests.FoldButton(window)));
    }

    /// <summary>Two real jobs held by a gate, in a toast window folded while they run, with fake dismissal timers.</summary>
    private sealed class FoldedBatch : IAsyncDisposable
    {
        private readonly string _root = Directory.CreateTempSubdirectory("filee-toast-fold-").FullName;
        private readonly TaskCompletionSource _gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _started;

        internal JobQueue Queue { get; }
        internal ConversionService Service { get; private set; } = null!;
        internal ToastWindow Window { get; private set; } = null!;
        internal List<Pending> Timers { get; } = [];

        private FoldedBatch(bool fail) =>
            Queue = new JobQueue(new ConverterCatalog([new GatedConverter(_gate.Task, fail)]));

        /// <param name="fail">Whether the engine fails each file.</param>
        /// <param name="ended">Sees each job's last update before the service does.</param>
        internal static async Task<FoldedBatch> StartAsync(bool fail, Action<ConversionJob>? ended = null)
        {
            TestServices.EnsureInitialized("en");
            var batch = new FoldedBatch(fail);
            try
            {
                batch.Start(ended);
                return batch;
            }
            catch
            {
                await batch.DisposeAsync();
                throw;
            }
        }

        private void Start(Action<ConversionJob>? ended)
        {
            AppHost.Get<ThemeService>().Apply(new ThemeSettings { ReduceMotion = true }, "en");
            if (ended is not null)
                Queue.JobUpdated += (_, job) => { if (job.State is not (JobState.Queued or JobState.Running)) ended(job); };
            var store = new UserDataStore(_root);
            store.Load();
            Service = new ConversionService(Queue, store, AppHost.Get<ILocalizer>(), AppHost.Get<IPlatformServices>(), new WebDownloader())
            {
                ScheduleToastDismissal = (action, delay) => { var timer = new Pending(action, delay); Timers.Add(timer); return timer; },
            };
            var finished = 0;
            Queue.JobFinished += (_, _) => { if (Interlocked.Increment(ref finished) == 2) _finished.TrySetResult(); };
            StartJob();
            StartJob();
            Window = new ToastWindow { DataContext = Service };
            Pump();
            Window.FitTo(new PixelRect(0, 0, 1920, 1080), 1);
            Pump();
            ToastNotificationTests.Fold(Window);
        }

        internal void StartJob()
        {
            var source = Path.Combine(_root, $"picture-{++_started}.jpg");
            File.WriteAllText(source, "x");
            Service.Start([source], new Preset { TargetFormat = "png" });
        }

        internal void OpenGate() => _gate.TrySetResult();

        /// <summary>Opens the gate, waits for both jobs and runs what they posted to the UI thread.</summary>
        internal async Task FinishAsync()
        {
            OpenGate();
            await _finished.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Pump();
        }

        /// <summary>Also cleans up a batch whose start failed part way, so any member may still be missing.</summary>
        public async ValueTask DisposeAsync()
        {
            OpenGate();
            Window?.Close();
            await Queue.DisposeAsync();
            AppHost.Get<ThemeService>().Apply(new ThemeSettings(), "en");
            Directory.Delete(_root, recursive: true);
        }
    }

    /// <summary>Holds each file until the gate opens, then writes a PNG or fails.</summary>
    private sealed class GatedConverter(Task gate, bool fail) : IConverter
    {
        public string Id => "gated";
        public string DisplayName => "gated";
        public IReadOnlyList<ConversionEdge> Edges { get; } = [new ConversionEdge("jpg", "png")];
        public int MaxParallelism => 0;
        public EngineStatus GetStatus() => EngineStatus.Available();

        public async Task<IReadOnlyList<string>> ConvertAsync(ConversionStep step, IProgress<double>? progress, CancellationToken cancellationToken)
        {
            await gate.WaitAsync(cancellationToken);
            if (fail) throw new InvalidOperationException("The gated test engine failed.");
            var output = step.Output.Allocate(step.To, null)!;
            await File.WriteAllTextAsync(output, "png", cancellationToken);
            return [output];
        }
    }

    private sealed class Pending(Action action, TimeSpan delay) : IDisposable
    {
        internal Action Action => action;
        internal TimeSpan Delay => delay;
        internal bool Disposed { get; private set; }
        public void Dispose() => Disposed = true;
    }

    private static void Pump()
    {
        for (var i = 0; i < 10; i++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }
    }
}
