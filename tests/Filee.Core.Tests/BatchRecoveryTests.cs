// Exercises batch recovery against interrupted records, destination races and failed journal writes.

using Filee.Core.Conversion;
using Filee.Core.History;
using Filee.Core.Presets;
using Filee.Core.Settings;
using Microsoft.Extensions.Logging.Abstractions;

namespace Filee.Core.Tests;

public sealed class BatchRecoveryTests
{
    [Fact]
    public async Task Resume_reuses_completed_outputs_and_keeps_original_batch_slots()
    {
        using var dir = new TempDir();
        var store = new UserDataStore(Path.Combine(dir.Path, "data"));
        var inputs = Enumerable.Range(1, 7).Select(i => dir.File($"input-{i}.jpg")).ToArray();
        var preset = new Preset { TargetFormat = "webp", Output = { FileNamePattern = "batch-{index}" } };
        var createdAt = new DateTime(2026, 12, 22, 12, 0, 0);
        var journal = Assert.IsType<BatchProgressJournal>(store.StartBatchProgress(preset, inputs.Select(StampSource).ToArray(),
            createdAt, "My conversion"));
        var id = Assert.Single(store.BatchProgressIds());
        var finishedOutput = dir.File("batch-1.webp", "published");
        var movedOutput = dir.File("batch-2.webp", "moved just before interruption");
        var partialTarget = Path.Combine(dir.Path, "batch-3.webp");
        var partial = BatchRecovery.TemporaryPath(id, partialTarget);
        var missingOutput = dir.File("batch-6.webp");
        var conflictedOutput = dir.File("batch-7.webp", "someone else's output");
        var conflictedTemp = BatchRecovery.TemporaryPath(id, conflictedOutput);
        File.WriteAllText(partial, "half-written");
        File.WriteAllText(conflictedTemp, "finished but never moved");
        await using (journal)
        {
            await journal.RecordAsync(new(0, BatchProgressStage.Published, BatchRecovery.TemporaryPath(id, finishedOutput), StampOutput(finishedOutput)));
            await journal.RecordAsync(new(1, BatchProgressStage.Ready, BatchRecovery.TemporaryPath(id, movedOutput), StampOutput(movedOutput)));
            await journal.RecordAsync(new(2, BatchProgressStage.Temporary, partial, new HistoryOutput { Path = partialTarget }));
            await journal.RecordAsync(new(5, BatchProgressStage.Published, BatchRecovery.TemporaryPath(id, missingOutput), StampOutput(missingOutput)));
            // Even matching metadata does not prove this output belongs to Filee while the stage file still exists.
            await journal.RecordAsync(new(6, BatchProgressStage.Ready, conflictedTemp, StampOutput(conflictedOutput)));
        }
        File.WriteAllText(inputs[3], "edited since the batch began");
        File.Delete(inputs[4]);
        File.Delete(missingOutput);

        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var engine = new FakeConverter("magick", new ConversionEdge("jpg", "webp")) { Gate = gate.Task };
        await using var queue = new JobQueue(new ConverterCatalog([engine]), userData: store);
        var batch = Assert.Single(queue.GetInterruptedBatches());
        Assert.Equal(createdAt, batch.CreatedAt);
        Assert.Equal("My conversion", batch.PresetName);
        Assert.Equal(new[]
        {
            BatchRecoveryState.Complete, BatchRecoveryState.Complete, BatchRecoveryState.Pending,
            BatchRecoveryState.ChangedSource, BatchRecoveryState.MissingSource, BatchRecoveryState.MissingOutput,
            BatchRecoveryState.DestinationConflict,
        }, batch.Files.Select(file => file.State));
        Assert.False(queue.IsBusy);
        Assert.Empty(engine.OriginalSources);

        var finished = ObserveCompletion(queue);
        try
        {
            Assert.NotNull(queue.ResumeBatch(batch.Id));
            Assert.Null(queue.ResumeBatch(batch.Id));
            Assert.Empty(queue.GetInterruptedBatches());
            Assert.False(queue.DismissBatch(batch.Id));
        }
        finally
        {
            gate.TrySetResult();
        }
        var job = await finished;

        Assert.Equal(JobState.Completed, job.State);
        Assert.Equal(inputs[2], Assert.Single(engine.OriginalSources));
        Assert.Equal(partialTarget, Assert.Single(job.Outputs));
        Assert.Equal("published", File.ReadAllText(finishedOutput));
        Assert.Equal("moved just before interruption", File.ReadAllText(movedOutput));
        Assert.Equal("someone else's output", File.ReadAllText(conflictedOutput));
        Assert.False(File.Exists(partial));
        Assert.False(File.Exists(conflictedTemp));
        Assert.False(File.Exists(journal.Path));
        Assert.Equal(4, Directory.GetFiles(dir.Path, "*.webp").Length);
    }

    [Fact]
    public async Task Dismiss_only_deletes_temporary_files_belonging_to_the_batch()
    {
        using var dir = new TempDir();
        var store = new UserDataStore(Path.Combine(dir.Path, "data"));
        var source = dir.File("input.jpg");
        var preset = new Preset { TargetFormat = "webp" };
        var journal = Assert.IsType<BatchProgressJournal>(store.StartBatchProgress(preset, [StampSource(source)]));
        var id = Assert.Single(store.BatchProgressIds());
        var result = dir.File("result.webp");
        var unrelated = dir.File("other.webp");
        var foreignTemp = BatchRecovery.TemporaryPath(Guid.NewGuid(), result);
        var ownedTemp = BatchRecovery.TemporaryPath(id, result);
        File.WriteAllText(foreignTemp, "another batch");
        File.WriteAllText(ownedTemp, "partial output");
        await using (journal)
        {
            await journal.RecordAsync(new(0, BatchProgressStage.Temporary, unrelated, new HistoryOutput { Path = result }));
            await journal.RecordAsync(new(0, BatchProgressStage.Temporary, foreignTemp, new HistoryOutput { Path = result }));
            await journal.RecordAsync(new(0, BatchProgressStage.Temporary, ownedTemp, new HistoryOutput { Path = result }));
        }

        await using var queue = new JobQueue(new ConverterCatalog([]), userData: store);
        Assert.True(queue.DismissBatch(id));

        Assert.False(File.Exists(journal.Path));
        Assert.False(File.Exists(ownedTemp));
        Assert.True(File.Exists(foreignTemp));
        Assert.True(File.Exists(unrelated));
        Assert.True(File.Exists(source));
        Assert.True(File.Exists(result));
        Assert.False(queue.IsBusy);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Cancelling_a_resume_discards_the_journal_and_only_its_temporary_files(bool whileQueued)
    {
        using var dir = new TempDir();
        var store = new UserDataStore(Path.Combine(dir.Path, "data"));
        var source = dir.File("input.jpg");
        var preset = new Preset { TargetFormat = "webp" };
        var journal = Assert.IsType<BatchProgressJournal>(store.StartBatchProgress(preset, [StampSource(source)]));
        var id = Assert.Single(store.BatchProgressIds());
        var existingOutput = dir.File("finished.webp", "existing output");
        var destination = Path.Combine(dir.Path, "input.webp");
        var temporary = BatchRecovery.TemporaryPath(id, destination);
        File.WriteAllText(temporary, "partial output");
        await using (journal)
            await journal.RecordAsync(new(0, BatchProgressStage.Temporary, temporary, new HistoryOutput { Path = destination }));

        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var engine = new FakeConverter("magick", new ConversionEdge("jpg", "webp")) { Gate = gate.Task };
        await using var queue = new JobQueue(new ConverterCatalog([engine]), userData: store);
        queue.JobUpdated += (_, job) =>
        {
            if (!whileQueued && job.Recovery?.Id == id && job.State == JobState.Running)
                job.Cancel();
        };
        var finished = new TaskCompletionSource<ConversionJob>(TaskCreationOptions.RunContinuationsAsynchronously);
        queue.JobFinished += (_, job) =>
        {
            if (job.Recovery?.Id == id)
                finished.TrySetResult(job);
        };
        if (whileQueued)
            queue.Enqueue([dir.File("blocking.jpg")], preset, "WebP");
        try
        {
            var resumed = Assert.IsType<ConversionJob>(queue.ResumeBatch(id));
            if (whileQueued)
                resumed.Cancel();
        }
        finally
        {
            gate.TrySetResult();
        }
        Assert.Equal(JobState.Cancelled, (await finished.Task.WaitAsync(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken)).State);

        Assert.DoesNotContain(source, engine.OriginalSources);
        Assert.Empty(queue.GetInterruptedBatches());
        Assert.False(File.Exists(journal.Path));
        Assert.False(File.Exists(temporary));
        Assert.True(File.Exists(source));
        Assert.Equal("existing output", File.ReadAllText(existingOutput));
    }

    [Fact]
    public async Task Allocator_keeps_a_destination_created_while_the_engine_writes()
    {
        using var dir = new TempDir();
        var store = new UserDataStore(Path.Combine(dir.Path, "data"));
        var inputs = new[] { dir.File("first.jpg"), dir.File("second.jpg") };
        var foreign = Path.Combine(dir.Path, "first.webp");
        string? firstStage = null;
        var engine = new WritingConverter((step, path) =>
        {
            if (step.InputPath != inputs[0])
                return;
            firstStage = path;
            File.WriteAllText(foreign, "external file");
        });
        await using var queue = new JobQueue(new ConverterCatalog([engine]), userData: store);
        var job = new ConversionJob(inputs, new Preset { TargetFormat = "webp" }, "WebP") { RecordBatchProgress = true };

        await queue.RunAsync(job);

        Assert.NotNull(firstStage);
        Assert.EndsWith(".part.webp", firstStage);
        Assert.Equal(dir.Path, Path.GetDirectoryName(firstStage));
        Assert.False(File.Exists(firstStage));
        Assert.Equal("external file", File.ReadAllText(foreign));
        Assert.Equal(FileState.Failed, job.Files[0].State);
        Assert.Equal(Path.Combine(dir.Path, "second.webp"), Assert.Single(job.Outputs));
        Assert.Empty(store.BatchProgressIds());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Failure_to_create_a_journal_does_not_stop_the_batch(bool oversized)
    {
        using var dir = new TempDir();
        var dataPath = oversized ? Path.Combine(dir.Path, "data") : dir.File("blocked-data-folder");
        var store = new UserDataStore(dataPath);
        var inputs = new[] { dir.File("first.jpg"), dir.File("second.jpg") };
        var preset = new Preset { TargetFormat = "webp", Name = oversized ? new string('x', 16 * 1024 * 1024) : "WebP" };
        var engine = new FakeConverter("magick", new ConversionEdge("jpg", "webp"));
        await using var queue = new JobQueue(new ConverterCatalog([engine]), userData: store);
        var job = new ConversionJob(inputs, preset, "WebP") { RecordBatchProgress = true };

        await queue.RunAsync(job);

        Assert.Equal(JobState.Completed, job.State);
        Assert.Equal(2, job.Outputs.Count());
        Assert.Empty(store.BatchProgressIds());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Conversion_finishes_when_the_active_journal_can_no_longer_be_written(bool diskFailure)
    {
        using var dir = new TempDir();
        var store = new UserDataStore(Path.Combine(dir.Path, "data"));
        var inputs = new[] { dir.File("first.jpg"), dir.File("second.jpg") };
        var preset = new Preset { TargetFormat = "webp" };
        var writeBlocked = false;
        var engine = new WritingConverter((_, _) => Volatile.Write(ref writeBlocked, true));
        var journal = Assert.IsType<BatchProgressJournal>(BatchProgressJournal.Start(store.Directory, preset,
            inputs.Select(StampSource).ToArray(), () => Volatile.Read(ref writeBlocked)
                ? diskFailure ? throw new IOException("Simulated disk failure") : false
                : true));
        var job = new ConversionJob(inputs, preset, "WebP")
        {
            Recovery = new(Assert.Single(store.BatchProgressIds()), journal, NullLogger.Instance),
        };
        await using var queue = new JobQueue(new ConverterCatalog([engine]), userData: store);

        await queue.RunAsync(job);

        Assert.Equal(JobState.Completed, job.State);
        Assert.Equal(2, job.Outputs.Count());
        Assert.False(File.Exists(journal.Path));
        Assert.Empty(Directory.GetFiles(dir.Path, "*.part.*"));
    }

    private static Task<ConversionJob> ObserveCompletion(JobQueue queue)
    {
        var finished = new TaskCompletionSource<ConversionJob>(TaskCreationOptions.RunContinuationsAsynchronously);
        queue.JobFinished += (_, job) => finished.TrySetResult(job);
        return finished.Task.WaitAsync(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken);
    }

    private static BatchProgressSource StampSource(string path)
    {
        var info = new FileInfo(path);
        return new(info.FullName, info.Length, info.LastWriteTimeUtc);
    }

    private static HistoryOutput StampOutput(string path)
    {
        var info = new FileInfo(path);
        return new() { Path = info.FullName, Length = info.Length, WrittenUtc = info.LastWriteTimeUtc };
    }

    private sealed class WritingConverter(Action<ConversionStep, string> allocated) : IConverter
    {
        public string Id => "magick";
        public string DisplayName => Id;
        public IReadOnlyList<ConversionEdge> Edges { get; } = [new("jpg", "webp")];
        public int MaxParallelism => 1;
        public EngineStatus GetStatus() => EngineStatus.Available();

        public async Task<IReadOnlyList<string>> ConvertAsync(ConversionStep step, IProgress<double>? progress, CancellationToken cancellationToken)
        {
            var output = Assert.IsType<string>(step.Output.Allocate("webp"));
            allocated(step, output);
            await File.WriteAllTextAsync(output, "converted file", cancellationToken);
            return [output];
        }
    }
}
