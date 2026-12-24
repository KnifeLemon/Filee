// Stores interrupted batch progress beside history.json. One writer appends checked, independently readable frames.

using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using System.Threading.Channels;
using Filee.Core.Presets;
using Filee.Core.Settings;

namespace Filee.Core.History;

/// <summary>A source file and its size and UTC modification time when the batch began.</summary>
public sealed record BatchProgressSource(string Path, long Length, DateTime WrittenUtc);

/// <summary>The immutable-on-disk description of a batch before any output is written.</summary>
public sealed record BatchProgressHeader(Preset Preset, BatchProgressSource[] Sources)
{
    public int Version { get; init; } = 1;
    public DateTime CreatedAt { get; init; }
    public string? PresetDisplayName { get; init; }
}

/// <summary>The progress recorded for one input, in order from allocating a temporary path to publishing its output.</summary>
public enum BatchProgressStage
{
    Temporary,
    Ready,
    Published,
}

/// <summary>One progress event. SourceIndex refers to the header, so repeated source paths remain distinct.</summary>
public sealed record BatchProgressRecord(int SourceIndex, BatchProgressStage Stage, string TemporaryPath, HistoryOutput? Output = null);

/// <summary>The original batch and its intact progress records.</summary>
public sealed record SavedBatchProgress(BatchProgressHeader Header, IReadOnlyList<BatchProgressRecord> Records);

/// <summary>Writes a separate per-batch journal. Disposing preserves it; normal completion removes it.</summary>
public sealed class BatchProgressJournal : IAsyncDisposable
{
    private const int PrefixLength = 73; // Eight hex length digits, a space and 64 hex checksum digits.
    private const int MaxFrameLength = 16 * 1024 * 1024;
    private const int MaxFlushGroup = 64;
    private static readonly TimeSpan FlushWindow = TimeSpan.FromMilliseconds(15);
    private static readonly FileeJsonContext Json = new(new JsonSerializerOptions(FileeJsonContext.Default.Options)
    {
        WriteIndented = false,
    });

    private sealed record Pending(byte[] Frame, TaskCompletionSource Written);

    private readonly FileStream _stream;
    private readonly Func<bool> _keepHistory;
    private readonly int _sourceCount;
    private readonly Channel<Pending> _pending = Channel.CreateUnbounded<Pending>(new UnboundedChannelOptions { SingleReader = true });
    private readonly Task _writer;

    private BatchProgressJournal(string path, FileStream stream, int sourceCount, Func<bool> keepHistory)
    {
        Path = path;
        _stream = stream;
        _sourceCount = sourceCount;
        _keepHistory = keepHistory;
        _writer = Task.Run(WriteAsync);
    }

    /// <summary>The journal file in the user data directory.</summary>
    public string Path { get; }

    internal static BatchProgressJournal? Start(string directory, Preset preset, IReadOnlyList<BatchProgressSource> sources,
        Func<bool> keepHistory, DateTime createdAt = default, string? presetDisplayName = null)
    {
        if (!keepHistory())
            return null;
        ArgumentOutOfRangeException.ThrowIfZero(sources.Count);

        // Only the preset snapshot and source metadata are saved. Job state can hold callbacks and prompted passwords.
        var header = new BatchProgressHeader(preset.Clone().WithoutPassword(mark: true), [.. sources])
        {
            CreatedAt = createdAt,
            PresetDisplayName = presetDisplayName,
        };
        var frame = Frame(header, Json.BatchProgressHeader);
        Directory.CreateDirectory(directory);
        var path = System.IO.Path.Combine(directory, $"batch-progress-{Guid.NewGuid():N}.journal");
        var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read | FileShare.Delete);
        try
        {
            stream.Write(frame);
            stream.Flush(flushToDisk: true);
            return new BatchProgressJournal(path, stream, sources.Count, keepHistory);
        }
        catch
        {
            try { stream.Dispose(); }
            finally { File.Delete(path); }
            throw;
        }
    }

    /// <summary>Appends one event and waits until its group has been flushed to disk.</summary>
    public async Task RecordAsync(BatchProgressRecord record)
    {
        if (record.SourceIndex < 0 || record.SourceIndex >= _sourceCount)
            throw new ArgumentOutOfRangeException(nameof(record));
        var pending = new Pending(Frame(record, Json.BatchProgressRecord), new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        await _pending.Writer.WriteAsync(pending).ConfigureAwait(false);
        await pending.Written.Task.ConfigureAwait(false);
    }

    /// <summary>Drains the writer and removes the journal after normal batch completion.</summary>
    public async Task CompleteAsync()
    {
        try { await DisposeAsync().ConfigureAwait(false); }
        finally { File.Delete(Path); }
    }

    /// <summary>Drains and closes the writer while leaving the batch available for recovery.</summary>
    public async ValueTask DisposeAsync()
    {
        _pending.Writer.TryComplete();
        await _writer.ConfigureAwait(false);
    }

    private async Task WriteAsync()
    {
        List<Pending> group = new(MaxFlushGroup);
        try
        {
            using (_stream)
            {
                while (await _pending.Reader.WaitToReadAsync().ConfigureAwait(false))
                {
                    // Let concurrent file completions share one disk flush.
                    await Task.Delay(FlushWindow).ConfigureAwait(false);
                    while (group.Count < MaxFlushGroup && _pending.Reader.TryRead(out var pending))
                        group.Add(pending);
                    if (!_keepHistory())
                    {
                        _pending.Writer.TryComplete();
                        _stream.Dispose();
                        File.Delete(Path);
                        while (_pending.Reader.TryRead(out var discarded))
                            group.Add(discarded);
                        foreach (var entry in group)
                            entry.Written.SetCanceled();
                        return;
                    }

                    foreach (var entry in group)
                        _stream.Write(entry.Frame);
                    _stream.Flush(flushToDisk: true);
                    foreach (var entry in group)
                        entry.Written.SetResult();
                    group.Clear();
                }
            }
            if (!_keepHistory())
                File.Delete(Path);
        }
        catch (Exception ex)
        {
            _pending.Writer.TryComplete(ex);
            foreach (var entry in group)
                entry.Written.TrySetException(ex);
            while (_pending.Reader.TryRead(out var pending))
                pending.Written.TrySetException(ex);
            throw;
        }
    }

    /// <summary>Reads the intact prefix. An incomplete header has no recoverable batch.</summary>
    public static SavedBatchProgress? Read(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return Read(stream, out _);
    }

    // A reader that doesn't share write access also excludes journals owned by running conversions.
    internal static SavedBatchProgress? ReadInterrupted(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        return Read(stream, out _);
    }

    internal static BatchProgressJournal? Reopen(string path, Func<bool> keepHistory, out SavedBatchProgress? saved)
    {
        saved = null;
        if (!keepHistory())
            return null;
        var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read | FileShare.Delete);
        try
        {
            saved = Read(stream, out var intactLength);
            if (saved is not null)
            {
                stream.SetLength(intactLength);
                stream.Position = intactLength;
                return new BatchProgressJournal(path, stream, saved.Header.Sources.Length, keepHistory);
            }
            stream.Dispose();
            return null;
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    private static SavedBatchProgress? Read(FileStream stream, out long intactLength)
    {
        var header = ReadFrame(stream, Json.BatchProgressHeader);
        intactLength = stream.Position;
        if (header is not { Version: 1, Sources.Length: > 0 } || header.Preset is null)
            return null;
        List<BatchProgressRecord> records = [];
        while (ReadFrame(stream, Json.BatchProgressRecord) is { } record)
        {
            if (record.SourceIndex < 0 || record.SourceIndex >= header.Sources.Length)
                throw new InvalidDataException("Batch progress refers to an unknown input.");
            records.Add(record);
            intactLength = stream.Position;
        }
        return new SavedBatchProgress(header, records);
    }

    // Each line starts with a fixed-size prefix so the reader can bound the allocation and check a torn last write.
    private static byte[] Frame<T>(T value, JsonTypeInfo<T> type)
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(value, type);
        if (payload.Length > MaxFrameLength)
            throw new InvalidDataException("Batch progress record is too large.");
        var prefix = payload.Length.ToString("X8", CultureInfo.InvariantCulture) + " " + Convert.ToHexString(SHA256.HashData(payload));
        var frame = new byte[PrefixLength + payload.Length + 1];
        Encoding.ASCII.GetBytes(prefix, frame);
        payload.CopyTo(frame, PrefixLength);
        frame[^1] = (byte)'\n';
        return frame;
    }

    private static T? ReadFrame<T>(FileStream stream, JsonTypeInfo<T> type) where T : class
    {
        Span<byte> prefix = stackalloc byte[PrefixLength];
        if (stream.ReadAtLeast(prefix, prefix.Length, false) != prefix.Length)
            return null;
        if (prefix[8] != (byte)' ' ||
            !int.TryParse(Encoding.ASCII.GetString(prefix[..8]), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var length) ||
            length is <= 0 or > MaxFrameLength)
            // A crash can zero the final sector, including the frame prefix. Keep the valid records before it.
            return null;
        if (stream.Length - stream.Position <= length)
            return null;

        var payload = new byte[length];
        stream.ReadExactly(payload);
        if (stream.ReadByte() != '\n' || Encoding.ASCII.GetString(prefix[9..]) != Convert.ToHexString(SHA256.HashData(payload)))
        {
            if (stream.Position == stream.Length)
                return null;
            throw new InvalidDataException("A batch progress frame was damaged before the end of the journal.");
        }

        return JsonSerializer.Deserialize(payload, type) ?? throw new InvalidDataException("Empty batch progress frame.");
    }
}
