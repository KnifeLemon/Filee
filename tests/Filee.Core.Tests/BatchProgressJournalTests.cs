// Batch progress survives a torn append and stays out of the data folder when history is disabled.

using Filee.Core.History;
using Filee.Core.Presets;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public sealed class BatchProgressJournalTests
{
    private static BatchProgressSource Source(string path) => new(path, 19, new DateTime(2026, 12, 21, 0, 0, 0, DateTimeKind.Utc));

    [Fact]
    public void History_off_does_not_create_a_recovery_file()
    {
        using var dir = new TempDir();
        var store = new UserDataStore(Path.Combine(dir.Path, "data"));
        store.Settings.KeepHistory = false;

        Assert.Null(store.StartBatchProgress(new Preset(), [Source(Path.Combine(dir.Path, "private.png"))]));
        Assert.False(Directory.Exists(store.Directory));
    }

    [Fact]
    public async Task The_header_keeps_the_original_recipe_and_leaves_out_the_password()
    {
        using var dir = new TempDir();
        var store = new UserDataStore(dir.Path);
        var source = Source(Path.Combine(dir.Path, "résumé.pdf"));
        var preset = new Preset { TargetFormat = "pdf", Pdf = { Password = "test-secret-not-on-disk" } };

        await using var journal = Assert.IsType<BatchProgressJournal>(store.StartBatchProgress(preset, [source]));
        preset.TargetFormat = "png";

        var saved = Assert.IsType<SavedBatchProgress>(BatchProgressJournal.Read(journal.Path));
        Assert.Equal(dir.Path, Path.GetDirectoryName(journal.Path));
        Assert.Equal(source, Assert.Single(saved.Header.Sources));
        Assert.Equal("pdf", saved.Header.Preset.TargetFormat);
        Assert.Empty(saved.Header.Preset.Pdf.Password);
        Assert.True(saved.Header.Preset.Pdf.PasswordLeftOut);
        await journal.DisposeAsync();
        Assert.DoesNotContain("test-secret-not-on-disk", await File.ReadAllTextAsync(journal.Path, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Parallel_file_completions_are_all_saved_before_their_writes_return()
    {
        using var dir = new TempDir();
        var store = new UserDataStore(dir.Path);
        const int count = 256;
        var sources = Enumerable.Range(0, count).Select(i => Source(Path.Combine(dir.Path, $"{i}.png"))).ToArray();
        await using var journal = Assert.IsType<BatchProgressJournal>(store.StartBatchProgress(new Preset(), sources));

        await Task.WhenAll(Enumerable.Range(0, count).Select(i => Task.Run(() =>
            journal.RecordAsync(new BatchProgressRecord(i, BatchProgressStage.Published, Path.Combine(dir.Path, $"{i}.part.webp"))),
            TestContext.Current.CancellationToken)));

        var saved = Assert.IsType<SavedBatchProgress>(BatchProgressJournal.Read(journal.Path));
        Assert.Equal(Enumerable.Range(0, count), saved.Records.Select(r => r.SourceIndex).Order());
        Assert.All(saved.Records, r => Assert.Equal(BatchProgressStage.Published, r.Stage));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(50)]
    [InlineData(100)]
    public async Task A_torn_tail_preserves_the_previous_finished_record(int bytesLeft)
    {
        using var dir = new TempDir();
        var store = new UserDataStore(dir.Path);
        var source = Source(Path.Combine(dir.Path, "input.png"));
        var final = new HistoryOutput { Path = Path.Combine(dir.Path, "output.webp"), Length = 832, WrittenUtc = source.WrittenUtc };
        var temp = Path.Combine(dir.Path, "output.part.webp");
        var journal = Assert.IsType<BatchProgressJournal>(store.StartBatchProgress(new Preset(), [source]));
        long completeLength;
        await using (journal)
        {
            await journal.RecordAsync(new BatchProgressRecord(0, BatchProgressStage.Ready, temp, final));
            completeLength = new FileInfo(journal.Path).Length;
            await journal.RecordAsync(new BatchProgressRecord(0, BatchProgressStage.Published, temp, final));
        }
        using (var stream = File.OpenWrite(journal.Path))
            stream.SetLength(completeLength + bytesLeft);

        var saved = Assert.IsType<SavedBatchProgress>(BatchProgressJournal.Read(journal.Path));
        var ready = Assert.Single(saved.Records);
        Assert.Equal(BatchProgressStage.Ready, ready.Stage);
        Assert.Equal(temp, ready.TemporaryPath);
        Assert.Equal(final.Path, ready.Output?.Path);
        Assert.Equal(final.Length, ready.Output?.Length);
        Assert.Equal(final.WrittenUtc, ready.Output?.WrittenUtc);
    }

    [Fact]
    public async Task A_last_frame_with_a_bad_checksum_does_not_hide_earlier_progress()
    {
        using var dir = new TempDir();
        var store = new UserDataStore(dir.Path);
        var journal = Assert.IsType<BatchProgressJournal>(
            store.StartBatchProgress(new Preset(), [Source(Path.Combine(dir.Path, "input.png"))]));
        var temp = Path.Combine(dir.Path, "output.part.webp");
        await using (journal)
        {
            await journal.RecordAsync(new BatchProgressRecord(0, BatchProgressStage.Temporary, temp));
            await journal.RecordAsync(new BatchProgressRecord(0, BatchProgressStage.Published, temp));
        }
        using (var stream = File.OpenWrite(journal.Path))
        {
            stream.Seek(-2, SeekOrigin.End);
            stream.WriteByte((byte)'?');
        }

        var saved = Assert.IsType<SavedBatchProgress>(BatchProgressJournal.Read(journal.Path));
        Assert.Equal(BatchProgressStage.Temporary, Assert.Single(saved.Records).Stage);
    }

    [Fact]
    public async Task A_zero_filled_tail_preserves_earlier_records_when_read_and_reopened()
    {
        using var dir = new TempDir();
        var store = new UserDataStore(dir.Path);
        var source = Source(Path.Combine(dir.Path, "input.png"));
        var first = new BatchProgressRecord(0, BatchProgressStage.Temporary, Path.Combine(dir.Path, "output.part.webp"));
        var journal = Assert.IsType<BatchProgressJournal>(store.StartBatchProgress(new Preset(), [source]));
        await using (journal)
            await journal.RecordAsync(first);
        var intactLength = new FileInfo(journal.Path).Length;
        using (var stream = File.OpenWrite(journal.Path))
            stream.SetLength(intactLength + 4096);

        Assert.Equal(first, Assert.Single(Assert.IsType<SavedBatchProgress>(BatchProgressJournal.Read(journal.Path)).Records));
        await using (var resumed = Assert.IsType<BatchProgressJournal>(BatchProgressJournal.Reopen(journal.Path, () => true, out var saved)))
        {
            Assert.Equal(first, Assert.Single(Assert.IsType<SavedBatchProgress>(saved).Records));
            await resumed.RecordAsync(first with { Stage = BatchProgressStage.Published });
        }
        Assert.Equal(new[] { BatchProgressStage.Temporary, BatchProgressStage.Published },
            Assert.IsType<SavedBatchProgress>(BatchProgressJournal.Read(journal.Path)).Records.Select(record => record.Stage));
    }

    [Fact]
    public async Task Completion_removes_the_journal_even_if_its_writer_failed()
    {
        using var dir = new TempDir();
        var source = Source(Path.Combine(dir.Path, "input.png"));
        var diskFull = false;
        var journal = Assert.IsType<BatchProgressJournal>(BatchProgressJournal.Start(dir.Path, new Preset(), [source],
            () => diskFull ? throw new IOException("Simulated disk failure") : true));
        diskFull = true;

        await Assert.ThrowsAsync<IOException>(() => journal.RecordAsync(new(0, BatchProgressStage.Temporary, "output.part.webp")));
        Assert.True(File.Exists(journal.Path));
        await Assert.ThrowsAsync<IOException>(() => journal.CompleteAsync());
        Assert.False(File.Exists(journal.Path));
    }

    [Fact]
    public async Task Clear_history_removes_closed_and_active_journals()
    {
        using var dir = new TempDir();
        var store = new UserDataStore(dir.Path);
        var source = Source(Path.Combine(dir.Path, "input.png"));
        var closed = Assert.IsType<BatchProgressJournal>(store.StartBatchProgress(new Preset(), [source]));
        await closed.DisposeAsync();
        await using var active = Assert.IsType<BatchProgressJournal>(store.StartBatchProgress(new Preset(), [source]));
        var unrelated = dir.File("preferences.txt");

        store.ClearHistory();

        Assert.False(File.Exists(closed.Path));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            active.RecordAsync(new(0, BatchProgressStage.Temporary, "output.part.webp")));
        Assert.False(File.Exists(active.Path));
        Assert.True(File.Exists(unrelated));
    }

    [Fact]
    public async Task Normal_completion_removes_the_journal()
    {
        using var dir = new TempDir();
        var store = new UserDataStore(dir.Path);
        await using var journal = Assert.IsType<BatchProgressJournal>(
            store.StartBatchProgress(new Preset(), [Source(Path.Combine(dir.Path, "input.png"))]));
        await journal.RecordAsync(new BatchProgressRecord(0, BatchProgressStage.Temporary, Path.Combine(dir.Path, "output.part.webp")));

        await journal.CompleteAsync();

        Assert.False(File.Exists(journal.Path));
    }

    [Fact]
    public async Task Turning_history_off_discards_the_open_journal()
    {
        using var dir = new TempDir();
        var store = new UserDataStore(dir.Path);
        await using var journal = Assert.IsType<BatchProgressJournal>(
            store.StartBatchProgress(new Preset(), [Source(Path.Combine(dir.Path, "input.png"))]));
        store.Settings.KeepHistory = false;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            journal.RecordAsync(new BatchProgressRecord(0, BatchProgressStage.Temporary, Path.Combine(dir.Path, "output.part.webp"))));

        Assert.False(File.Exists(journal.Path));
    }
}
