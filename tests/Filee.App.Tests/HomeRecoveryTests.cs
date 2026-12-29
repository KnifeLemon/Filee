// Drives the Home recovery card against real journals and the desktop conversion queue.

using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.Input;
using Filee.App.Services;
using Filee.App.ViewModels.Pages;
using Filee.App.Views.Pages;
using Filee.Core.Conversion;
using Filee.Core.History;
using Filee.Core.Localization;
using Filee.Core.Platform;
using Filee.Core.Presets;
using Filee.Core.Settings;
using Filee.Core.Web;

namespace Filee.App.Tests;

[Collection("MainWindow")]
public sealed class HomeRecoveryTests
{
    [AvaloniaFact]
    public async Task Home_shows_recovery_details_and_resumes_only_on_request()
    {
        await using var fixture = new RecoveryFixture();
        var completed = fixture.Write("finished.jpg", "first");
        var pending = fixture.Write("pending.jpg", "second");
        var missing = fixture.Write("missing.jpg", "third");
        var output = fixture.Write("finished.webp", "existing result");
        var journal = fixture.StartJournal(completed, pending, missing);
        var id = Assert.Single(fixture.Store.BatchProgressIds());
        var outputInfo = new FileInfo(output);
        await using (journal)
            await journal.RecordAsync(new(0, BatchProgressStage.Published, BatchRecovery.TemporaryPath(id, output),
                new HistoryOutput { Path = output, Length = outputInfo.Length, WrittenUtc = outputInfo.LastWriteTimeUtc }));
        File.Delete(missing);

        using var model = fixture.Home();
        await model.RecoveryLoaded;
        var card = Assert.Single(model.InterruptedBatches);
        Assert.Equal("1 finished · 1 ready to resume · 1 to review", card.Summary);
        Assert.Equal(["Finished", "Ready to resume", "Source file is missing"], card.Files.Select(file => file.Status));
        Assert.Empty(fixture.Service.Jobs);
        Assert.False(fixture.Queue.IsBusy);

        var page = new HomePage { DataContext = model, Margin = new Avalonia.Thickness(22) };
        var window = new Window { Width = 800, Height = 735, Content = new ScrollViewer { Content = page } };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            var details = Find<Button>(page, "RecoveryDetailsButton");
            details.Command!.Execute(details.CommandParameter);
            Dispatcher.UIThread.RunJobs();
            Assert.True(Find<ListBox>(page, "RecoveryFiles").IsEffectivelyVisible);
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            RenderTests.Save(window, "page-home-batch-recovery-en.png");

            var resume = Find<Button>(page, "ResumeRecoveryButton");
            Assert.True(resume.IsEffectivelyEnabled);
            var finished = new TaskCompletionSource<ConversionJob>(TaskCreationOptions.RunContinuationsAsynchronously);
            fixture.Queue.JobFinished += (_, job) => finished.TrySetResult(job);
            await Assert.IsAssignableFrom<IAsyncRelayCommand>(resume.Command).ExecuteAsync(resume.CommandParameter);
            var job = Assert.Single(fixture.Service.ToastJobs);
            Assert.Same(job.Job, await finished.Task.WaitAsync(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken));

            Assert.Equal(JobState.Completed, job.Job.State);
            Assert.Equal(pending, Assert.Single(fixture.Engine.Converted));
            Assert.Equal("existing result", File.ReadAllText(output));
            Assert.True(File.Exists(Path.Combine(fixture.Root, "pending.webp")));
            Assert.Empty(model.InterruptedBatches);
            Assert.False(File.Exists(journal.Path));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Home_can_dismiss_a_batch_with_no_resumable_files()
    {
        await using var fixture = new RecoveryFixture();
        var missing = fixture.Write("missing.jpg", "input");
        var journal = fixture.StartJournal(missing);
        var id = Assert.Single(fixture.Store.BatchProgressIds());
        var destination = Path.Combine(fixture.Root, "missing.webp");
        var stage = BatchRecovery.TemporaryPath(id, destination);
        File.WriteAllText(stage, "partial result");
        var other = fixture.Write("other.webp", "unrelated result");
        await using (journal)
            await journal.RecordAsync(new(0, BatchProgressStage.Temporary, stage, new HistoryOutput { Path = destination }));
        File.Delete(missing);

        using var model = fixture.Home();
        await model.RecoveryLoaded;
        var card = Assert.Single(model.InterruptedBatches);
        Assert.False(card.CanResume);
        await model.ResumeBatchCommand.ExecuteAsync(card);
        Assert.Same(card, Assert.Single(model.InterruptedBatches));
        await model.DismissBatchCommand.ExecuteAsync(card);

        Assert.False(model.HasRecovery);
        Assert.Empty(fixture.Service.Jobs);
        Assert.False(File.Exists(journal.Path));
        Assert.False(File.Exists(stage));
        Assert.Equal("unrelated result", File.ReadAllText(other));
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Watch_jobs_and_explicitly_cancelled_jobs_leave_no_recovery_card(bool watchFolder)
    {
        await using var fixture = new RecoveryFixture(holdConversion: true);
        var files = new[] { fixture.Write("first.jpg", "first"), fixture.Write("second.jpg", "second") };
        var interactive = watchFolder ? null : fixture.Service.Start(files, fixture.Preset);
        Task finished = watchFolder ? fixture.Service.RunAsync(files, fixture.Preset, "watched") : fixture.Service.WhenFinished(interactive!);
        try
        {
            await fixture.Engine.Started.Task.WaitAsync(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken);
            if (watchFolder)
                Assert.Empty(fixture.Store.BatchProgressIds());
            else
            {
                Assert.Single(fixture.Store.BatchProgressIds());
                interactive!.CancelCommand.Execute(null);
            }
        }
        finally
        {
            fixture.Engine.Release?.TrySetResult();
        }
        await finished.WaitAsync(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken);

        using var model = fixture.Home();
        await model.RecoveryLoaded;
        Assert.False(model.HasRecovery);
        Assert.Empty(fixture.Store.BatchProgressIds());
        Assert.Equal(watchFolder ? JobState.Completed : JobState.Cancelled, Assert.Single(fixture.Service.Jobs).Job.State);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Turning_off_or_clearing_recent_conversions_removes_visible_recovery_cards(bool clearHistory)
    {
        await using var fixture = new RecoveryFixture();
        var journal = fixture.StartJournal(fixture.Write("pending.jpg", "input"));
        await journal.DisposeAsync();

        using var model = fixture.Home();
        await model.RecoveryLoaded;
        Assert.True(model.HasRecovery);

        if (clearHistory)
            model.ClearHistoryCommand.Execute(null);
        else
        {
            fixture.Store.Settings.KeepHistory = false;
            fixture.Store.SaveSettings();
        }
        Dispatcher.UIThread.RunJobs();
        await model.RecoveryLoaded;

        Assert.False(model.HasRecovery);
        Assert.False(File.Exists(journal.Path));
        Assert.Empty(fixture.Service.Jobs);
    }

    private static T Find<T>(Control root, string name) where T : Control =>
        Assert.Single(root.GetVisualDescendants().OfType<T>(), control => control.Name == name);

    private sealed class RecoveryFixture : IAsyncDisposable
    {
        private readonly ILocalizer _loc;
        private readonly IPlatformServices _platform;
        private readonly StagedFiles _staged;

        internal RecoveryFixture(bool holdConversion = false)
        {
            TestServices.EnsureInitialized("en");
            _loc = AppHost.Get<ILocalizer>();
            _platform = AppHost.Get<IPlatformServices>();
            Store = new UserDataStore(Path.Combine(Root, "data"));
            Engine = new ImageConverter(holdConversion);
            Queue = new JobQueue(new ConverterCatalog([Engine]), userData: Store);
            Service = new ConversionService(Queue, Store, _loc, _platform, new WebDownloader());
            _staged = new StagedFiles(Queue, _loc);
        }

        internal string Root { get; } = Directory.CreateTempSubdirectory("filee-home-recovery-").FullName;
        internal Preset Preset { get; } = new() { Name = "Convert images to WebP", TargetFormat = "webp" };
        internal UserDataStore Store { get; }
        internal JobQueue Queue { get; }
        internal ConversionService Service { get; }
        internal ImageConverter Engine { get; }

        internal HomePageViewModel Home() => new(Store, _loc, _platform, _staged, conversions: Service);

        internal string Write(string name, string content)
        {
            var path = Path.Combine(Root, name);
            File.WriteAllText(path, content);
            return path;
        }

        internal BatchProgressJournal StartJournal(params string[] paths) =>
            Assert.IsType<BatchProgressJournal>(Store.StartBatchProgress(Preset, paths.Select(path =>
            {
                var info = new FileInfo(path);
                return new BatchProgressSource(path, info.Length, info.LastWriteTimeUtc);
            }).ToArray(), new DateTime(2026, 12, 24, 14, 15, 0), Preset.Name));

        public async ValueTask DisposeAsync()
        {
            _staged.Dispose();
            Engine.Release?.TrySetResult();
            await Queue.DisposeAsync();
            Directory.Delete(Root, recursive: true);
        }
    }

    private sealed class ImageConverter(bool holdConversion) : IConverter
    {
        internal TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource? Release { get; } = holdConversion ? new(TaskCreationOptions.RunContinuationsAsynchronously) : null;
        internal List<string> Converted { get; } = [];
        public string Id => "magick";
        public string DisplayName => Id;
        public IReadOnlyList<ConversionEdge> Edges { get; } = [new("jpg", "webp")];
        public int MaxParallelism => 1;
        public EngineStatus GetStatus() => EngineStatus.Available();

        public async Task<IReadOnlyList<string>> ConvertAsync(ConversionStep step, IProgress<double>? progress, CancellationToken cancellationToken)
        {
            var output = Assert.IsType<string>(step.Output.Allocate("webp"));
            Started.TrySetResult();
            if (Release is { } release)
                await release.Task.WaitAsync(cancellationToken);
            await File.WriteAllTextAsync(output, "converted", cancellationToken);
            Converted.Add(step.InputPath);
            return [output];
        }
    }
}
