// Memory-aware ImageMagick parallelism gate (issue #2102): Auto mode waits when free physical memory is low and
// another conversion is running, always lets at least one run, honours cancellation promptly, respects a manual cap,
// logs once per batch, and leaves other engines untouched.

using Filee.Core.Conversion;
using Filee.Core.Platform;
using Filee.Core.Presets;
using Filee.Core.Settings;
using Microsoft.Extensions.Logging;

namespace Filee.Core.Tests;

public sealed class ImageMemoryGateTests
{
    private const long MiB = 1024L * 1024;
    private const long GiB = 1024L * MiB;

    [Fact]
    public async Task Low_memory_with_none_running_starts_at_once()
    {
        var ct = TestContext.Current.CancellationToken;
        // Only 100 MiB free on a 16 GiB machine (well below the 1.6 GiB reserve), plus a 4 GiB picture estimate.
        var gate = new ImageMemoryGate(
            readMemory: () => new PhysicalMemory(100 * MiB, 16 * GiB),
            autoMaxParallelism: 8,
            pollDelay: TimeSpan.FromSeconds(10));

        var waited = false;
        using var lease = await gate.AcquireAsync(4 * GiB, _ => waited = true, ct).WaitAsync(TimeSpan.FromSeconds(2), ct);

        Assert.False(waited);
        Assert.Equal(1, gate.ActiveCount);
    }

    [Fact]
    public async Task Low_memory_with_one_running_waits_until_the_running_one_finishes()
    {
        var ct = TestContext.Current.CancellationToken;
        var gate = new ImageMemoryGate(
            readMemory: () => new PhysicalMemory(500 * MiB, 16 * GiB),
            autoMaxParallelism: 8,
            pollDelay: TimeSpan.FromSeconds(10));

        var first = await gate.AcquireAsync(0, cancellationToken: ct);
        var waitNotified = new TaskCompletionSource<MemoryWaitInfo>(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondTask = gate.AcquireAsync(0, info => waitNotified.TrySetResult(info), ct);

        var waitInfo = await waitNotified.Task.WaitAsync(TimeSpan.FromSeconds(2), ct);
        Assert.Equal(1, waitInfo.ActiveCount);
        Assert.False(secondTask.IsCompleted);

        // Finishing the first wakes the second immediately without waiting for the 10 s poll interval.
        first.Dispose();
        using var second = await secondTask.WaitAsync(TimeSpan.FromSeconds(2), ct);
        Assert.Equal(1, gate.ActiveCount);
    }

    [Fact]
    public async Task Low_memory_with_one_running_waits_until_memory_recovers()
    {
        var ct = TestContext.Current.CancellationToken;
        var available = 500 * MiB;
        var gate = new ImageMemoryGate(
            readMemory: () => new PhysicalMemory(Volatile.Read(ref available), 16 * GiB),
            autoMaxParallelism: 8,
            pollDelay: TimeSpan.FromMilliseconds(20),
            settleDuration: TimeSpan.Zero);

        using var first = await gate.AcquireAsync(200 * MiB, cancellationToken: ct);
        var waitNotified = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondTask = gate.AcquireAsync(200 * MiB, _ => waitNotified.TrySetResult(), ct);

        await waitNotified.Task.WaitAsync(TimeSpan.FromSeconds(2), ct);
        Assert.False(secondTask.IsCompleted);

        // Memory recovers above reserve (1.6 GiB) + estimate (200 MiB).
        Volatile.Write(ref available, 4 * GiB);
        using var second = await secondTask.WaitAsync(TimeSpan.FromSeconds(2), ct);
        Assert.Equal(2, gate.ActiveCount);
    }

    [Fact]
    public async Task Cancellation_while_waiting_throws_promptly()
    {
        var ct = TestContext.Current.CancellationToken;
        var gate = new ImageMemoryGate(
            readMemory: () => new PhysicalMemory(200 * MiB, 16 * GiB),
            autoMaxParallelism: 8,
            pollDelay: TimeSpan.FromSeconds(30));

        using var first = await gate.AcquireAsync(0, cancellationToken: ct);
        var waitNotified = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var waitCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var secondTask = gate.AcquireAsync(0, _ => waitNotified.TrySetResult(), waitCts.Token);

        await waitNotified.Task.WaitAsync(TimeSpan.FromSeconds(2), ct);
        await waitCts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => secondTask.WaitAsync(TimeSpan.FromSeconds(2), ct));
        Assert.Equal(1, gate.ActiveCount);
    }

    [Fact]
    public async Task Unknown_memory_does_not_wait()
    {
        var ct = TestContext.Current.CancellationToken;
        var gate = new ImageMemoryGate(
            readMemory: () => null,
            autoMaxParallelism: 4,
            pollDelay: TimeSpan.FromSeconds(10));

        var waited = false;
        using var a = await gate.AcquireAsync(2 * GiB, _ => waited = true, ct).WaitAsync(TimeSpan.FromSeconds(2), ct);
        using var b = await gate.AcquireAsync(2 * GiB, _ => waited = true, ct).WaitAsync(TimeSpan.FromSeconds(2), ct);
        using var c = await gate.AcquireAsync(2 * GiB, _ => waited = true, ct).WaitAsync(TimeSpan.FromSeconds(2), ct);

        Assert.False(waited);
        Assert.Equal(3, gate.ActiveCount);
    }

    [Fact]
    public async Task Recently_started_estimates_prevent_burst_overshoot_until_settled()
    {
        var ct = TestContext.Current.CancellationToken;
        // 16 GiB total -> 1.6 GiB reserve. 2.8 GiB free -> 1.2 GiB headroom.
        // One 800 MiB picture fits, two at once (1.6 GiB > 1.2 GiB headroom) wait until the first finishes.
        var gate = new ImageMemoryGate(
            readMemory: () => new PhysicalMemory(2800 * MiB, 16 * GiB),
            autoMaxParallelism: 8,
            pollDelay: TimeSpan.FromSeconds(10),
            settleDuration: TimeSpan.FromSeconds(30));

        var first = await gate.AcquireAsync(800 * MiB, cancellationToken: ct);
        var waitNotified = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondTask = gate.AcquireAsync(800 * MiB, _ => waitNotified.TrySetResult(), ct);

        await waitNotified.Task.WaitAsync(TimeSpan.FromSeconds(2), ct);
        Assert.False(secondTask.IsCompleted);

        first.Dispose();
        using var second = await secondTask.WaitAsync(TimeSpan.FromSeconds(2), ct);
        Assert.Equal(1, gate.ActiveCount);
    }

    [Fact]
    public async Task Manual_limit_caps_concurrent_magick_conversions_in_job_queue()
    {
        using var dir = new TempDir();
        var sources = Enumerable.Range(1, 6).Select(i => dir.File($"photo{i}.png")).ToList();
        var converter = new TrackingConverter("magick", delay: TimeSpan.FromMilliseconds(40), new ConversionEdge("png", "jxl"));
        // Even with low reported memory, a manual limit of 2 lets up to 2 run and never more than 2.
        var gate = new ImageMemoryGate(
            readMemory: () => new PhysicalMemory(100 * MiB, 16 * GiB),
            autoMaxParallelism: 8,
            pollDelay: TimeSpan.FromMilliseconds(20))
        {
            ManualLimit = 2,
        };
        await using var queue = new JobQueue(new ConverterCatalog([converter]), imageMemoryGate: gate);

        var job = new ConversionJob(sources, new Preset { TargetFormat = "jxl" }, "Test");
        await queue.RunAsync(job);

        Assert.Equal(JobState.Completed, job.State);
        Assert.Equal(6, converter.TotalCalls);
        Assert.InRange(converter.PeakConcurrent, 1, 2);
        if (Environment.ProcessorCount >= 2)
            Assert.Equal(2, converter.PeakConcurrent);
    }

    [Fact]
    public async Task Job_queue_throttles_only_magick_and_logs_once_per_batch()
    {
        using var dir = new TempDir();
        var sources = Enumerable.Range(1, 4).Select(i => dir.File($"pic{i}.png")).ToList();
        var magick = new TrackingConverter("magick", delay: TimeSpan.FromMilliseconds(40), new ConversionEdge("png", "jxl"));
        var logger = new RecordingLogger<JobQueue>();
        var gate = new ImageMemoryGate(
            readMemory: () => new PhysicalMemory(200 * MiB, 16 * GiB),
            autoMaxParallelism: 8,
            pollDelay: TimeSpan.FromMilliseconds(20));

        await using var queue = new JobQueue(new ConverterCatalog([magick]), log: logger, imageMemoryGate: gate);
        var job = new ConversionJob(sources, new Preset { TargetFormat = "jxl" }, "Test");
        await queue.RunAsync(job);

        Assert.Equal(JobState.Completed, job.State);
        Assert.Equal(1, magick.PeakConcurrent);
        if (Environment.ProcessorCount >= 2)
            Assert.Single(logger.Messages, m => m.Contains("Waiting for free memory", StringComparison.Ordinal));

        // Another engine ("other") is not throttled by the ImageMagick memory gate.
        var otherSources = Enumerable.Range(1, 4).Select(i => dir.File($"doc{i}.txt")).ToList();
        var other = new BarrierConverter("other", requiredConcurrent: Math.Min(2, Environment.ProcessorCount), new ConversionEdge("txt", "md"));
        await using var otherQueue = new JobQueue(new ConverterCatalog([other]), imageMemoryGate: gate);
        var otherJob = new ConversionJob(otherSources, new Preset { TargetFormat = "md" }, "Other");
        await otherQueue.RunAsync(otherJob).WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        Assert.Equal(JobState.Completed, otherJob.State);
    }

    [Fact]
    public void Settings_round_trip_missing_reads_as_auto_and_choices_fit_core_count()
    {
        using var dir = new TempDir();
        File.WriteAllText(Path.Combine(dir.Path, "settings.json"),
            $$"""{ "schemaVersion": {{AppSettings.CurrentSchemaVersion}}, "keepFileDates": true }""");

        var store = new UserDataStore(dir.Path);
        store.Load();
        Assert.Equal(0, store.Settings.ImageParallelism);
        Assert.True(store.Settings.KeepFileDates);

        store.Settings.ImageParallelism = 4;
        store.SaveSettings();
        var reloaded = new UserDataStore(dir.Path);
        reloaded.Load();
        Assert.Equal(4, reloaded.Settings.ImageParallelism);

        Assert.Equal(0, AppSettings.NormalizeImageParallelism(-5));
        Assert.Equal(0, AppSettings.NormalizeImageParallelism(0));
        Assert.Equal(2, AppSettings.NormalizeImageParallelism(2));
        Assert.Equal([0, 1], AppSettings.ImageParallelismChoices(1));
        Assert.Equal([0, 1, 2, 4], AppSettings.ImageParallelismChoices(4));
        Assert.Equal([0, 1, 2, 4, 8], AppSettings.ImageParallelismChoices(12));
        Assert.Equal([0, 1, 2, 4, 8, 16], AppSettings.ImageParallelismChoices(16));
        Assert.Equal([0, 1, 2, 4, 3], AppSettings.ImageParallelismChoices(4, current: 3));
    }

    private sealed class TrackingConverter(string id, TimeSpan delay, params ConversionEdge[] edges) : IConverter
    {
        private int _running;
        private int _peak;
        private int _total;

        public string Id => id;
        public string DisplayName => id;
        public IReadOnlyList<ConversionEdge> Edges => edges;
        public int MaxParallelism => 0;
        public int PeakConcurrent => Volatile.Read(ref _peak);
        public int TotalCalls => Volatile.Read(ref _total);
        public EngineStatus GetStatus() => EngineStatus.Available();

        public async Task<IReadOnlyList<string>> ConvertAsync(ConversionStep step, IProgress<double>? progress, CancellationToken cancellationToken)
        {
            var current = Interlocked.Increment(ref _running);
            Interlocked.Increment(ref _total);
            int observed;
            while ((observed = Volatile.Read(ref _peak)) < current)
                Interlocked.CompareExchange(ref _peak, current, observed);
            try
            {
                await Task.Delay(delay, cancellationToken);
                var path = step.Output.Allocate(step.To);
                if (path is null)
                    return [];
                await File.WriteAllTextAsync(path, "ok", cancellationToken);
                return [path];
            }
            finally
            {
                Interlocked.Decrement(ref _running);
            }
        }
    }

    private sealed class BarrierConverter(string id, int requiredConcurrent, params ConversionEdge[] edges) : IConverter
    {
        private readonly TaskCompletionSource _bothEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _entered;

        public string Id => id;
        public string DisplayName => id;
        public IReadOnlyList<ConversionEdge> Edges => edges;
        public int MaxParallelism => 0;
        public EngineStatus GetStatus() => EngineStatus.Available();

        public async Task<IReadOnlyList<string>> ConvertAsync(ConversionStep step, IProgress<double>? progress, CancellationToken cancellationToken)
        {
            if (Interlocked.Increment(ref _entered) >= requiredConcurrent)
                _bothEntered.TrySetResult();
            await _bothEntered.Task.WaitAsync(TimeSpan.FromSeconds(3), cancellationToken);
            var path = step.Output.Allocate(step.To);
            if (path is null)
                return [];
            await File.WriteAllTextAsync(path, "ok", cancellationToken);
            return [path];
        }
    }

    private sealed class RecordingLogger<T> : ILogger<T>
    {
        private readonly Lock _lock = new();
        private readonly List<string> _messages = [];

        public IReadOnlyList<string> Messages
        {
            get
            {
                lock (_lock)
                    return [.. _messages];
            }
        }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (_lock)
                _messages.Add(formatter(state, exception));
        }
    }
}
