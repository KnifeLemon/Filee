// Limits how many ImageMagick conversions run at once (issue #2102): either a fixed count chosen in Settings, or
// automatic (up to one per logical core, pausing new starts while free physical memory is below the reserve plus the
// next picture's estimated working memory). Always lets at least one conversion run so a batch can never deadlock.

using Filee.Core.Platform;

namespace Filee.Core.Conversion;

/// <summary>Snapshot reported when <see cref="ImageMemoryGate"/> pauses a start while waiting for free memory.</summary>
/// <param name="AvailableBytes">Free physical memory reported by the OS.</param>
/// <param name="TotalBytes">Total physical memory installed.</param>
/// <param name="NeededBytes">Reserve plus the next picture's estimated working memory.</param>
/// <param name="ActiveCount">ImageMagick conversions already running.</param>
public readonly record struct MemoryWaitInfo(long AvailableBytes, long TotalBytes, long NeededBytes, int ActiveCount);

/// <summary>
/// Gates concurrent ImageMagick conversions by a manual limit or by available physical memory.
/// </summary>
public sealed class ImageMemoryGate
{
    /// <summary>Minimum physical memory left untouched before starting another ImageMagick conversion (1.5 GiB).</summary>
    public const long MinReserveBytes = 1536L * 1024 * 1024;

    /// <summary>Share of total physical memory kept free (10 %, whichever is larger than <see cref="MinReserveBytes"/>).</summary>
    public const double ReserveFraction = 0.10;

    /// <summary>How often a waiting conversion re-checks free physical memory when no running conversion finishes first.</summary>
    public static readonly TimeSpan DefaultPollDelay = TimeSpan.FromMilliseconds(250);

    /// <summary>
    /// How long a newly admitted picture's estimated memory counts against free RAM before the OS's own free-memory
    /// counter reflects its allocations, preventing a burst of parallel starts from overshooting available memory.
    /// </summary>
    public static readonly TimeSpan DefaultSettleDuration = TimeSpan.FromSeconds(2);

    private readonly Func<PhysicalMemory?>? _readMemory;
    private readonly int _autoMaxParallelism;
    private readonly TimeSpan _pollDelay;
    private readonly TimeSpan _settleDuration;
    private readonly TimeProvider _timeProvider;
    private readonly Lock _lock = new();
    private readonly List<Reservation> _reservations = [];
    private TaskCompletionSource _changed = NewSignal();
    private int _active;
    private int _manualLimit;

    /// <param name="readMemory">Reads current free and total physical memory; null (or returning null) disables memory waiting.</param>
    /// <param name="autoMaxParallelism">Upper bound in Auto mode; defaults to <see cref="Environment.ProcessorCount"/>.</param>
    /// <param name="pollDelay">Delay between free-memory re-checks while waiting; defaults to <see cref="DefaultPollDelay"/>.</param>
    /// <param name="settleDuration">How long a started conversion's estimate is held as pending RAM; defaults to <see cref="DefaultSettleDuration"/>.</param>
    /// <param name="timeProvider">Clock for polling and reservation expiry; defaults to <see cref="TimeProvider.System"/>.</param>
    public ImageMemoryGate(
        Func<PhysicalMemory?>? readMemory = null,
        int? autoMaxParallelism = null,
        TimeSpan? pollDelay = null,
        TimeSpan? settleDuration = null,
        TimeProvider? timeProvider = null)
    {
        _readMemory = readMemory;
        _autoMaxParallelism = Math.Max(1, autoMaxParallelism ?? Environment.ProcessorCount);
        _pollDelay = pollDelay is { } delay && delay > TimeSpan.Zero ? delay : DefaultPollDelay;
        _settleDuration = settleDuration is { } settle && settle >= TimeSpan.Zero ? settle : DefaultSettleDuration;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <summary>
    /// Manual cap on concurrent ImageMagick conversions: 0 (default) means Auto (up to one per core, throttled by free
    /// memory); a positive number caps concurrency at that count without waiting on free memory.
    /// </summary>
    public int ManualLimit
    {
        get
        {
            lock (_lock)
                return _manualLimit;
        }
        set
        {
            var normalized = value > 0 ? value : 0;
            TaskCompletionSource? signal = null;
            lock (_lock)
            {
                if (_manualLimit == normalized)
                    return;
                _manualLimit = normalized;
                signal = SwapSignalLocked();
            }
            signal.TrySetResult();
        }
    }

    /// <summary>True when a pixel-based memory estimate will be used (Auto mode with a working memory reader).</summary>
    public bool NeedsEstimate => _readMemory is not null && ManualLimit <= 0;

    /// <summary>Number of ImageMagick conversions currently holding a slot.</summary>
    public int ActiveCount
    {
        get
        {
            lock (_lock)
                return _active;
        }
    }

    /// <summary>Physical memory kept free for the OS and other apps: <c>max(1.5 GiB, 10 % of total)</c>.</summary>
    public static long ReserveBytes(long totalBytes) =>
        Math.Max(MinReserveBytes, (long)(Math.Max(0, totalBytes) * ReserveFraction));

    /// <summary>
    /// Waits until a slot is available (and, in Auto mode when another conversion is already running, until free
    /// physical memory covers the reserve plus <paramref name="estimatedBytes"/>). Dispose the returned lease when
    /// the conversion ends.
    /// </summary>
    /// <param name="estimatedBytes">Estimated working memory for the next picture, or 0 when unknown.</param>
    /// <param name="onMemoryWait">Called once if this call has to pause because free physical memory is low.</param>
    /// <param name="cancellationToken">Cancels waiting immediately.</param>
    public async Task<IDisposable> AcquireAsync(
        long estimatedBytes = 0,
        Action<MemoryWaitInfo>? onMemoryWait = null,
        CancellationToken cancellationToken = default)
    {
        var estimate = Math.Max(0, estimatedBytes);
        var notifiedWait = false;

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            Task waitForChange;
            MemoryWaitInfo? memoryWait = null;

            lock (_lock)
            {
                var manual = _manualLimit;
                var limit = manual > 0 ? manual : _autoMaxParallelism;
                if (_active < limit)
                {
                    if (manual > 0 || _active == 0 || HasEnoughMemoryLocked(estimate, out memoryWait))
                    {
                        _active++;
                        var reservation = manual <= 0 ? AddReservationLocked(estimate) : null;
                        return new Lease(this, reservation);
                    }
                }
                waitForChange = _changed.Task;
            }

            if (memoryWait is { } info)
            {
                if (!notifiedWait)
                {
                    notifiedWait = true;
                    onMemoryWait?.Invoke(info);
                }

                // Wake immediately if a running conversion finishes or the setting changes; otherwise re-check OS
                // memory after the poll interval. Cancellation wakes and throws right away.
                using var poll = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                var delayTask = Task.Delay(_pollDelay, _timeProvider, poll.Token);
                var completed = await Task.WhenAny(waitForChange, delayTask);
                if (completed == waitForChange)
                    poll.Cancel();
                else
                    cancellationToken.ThrowIfCancellationRequested();
            }
            else
            {
                await waitForChange.WaitAsync(cancellationToken);
            }
        }
    }

    private bool HasEnoughMemoryLocked(long estimate, out MemoryWaitInfo? waitInfo)
    {
        waitInfo = null;
        if (_readMemory is null)
            return true;
        var memory = _readMemory();
        if (memory is not { TotalBytes: > 0 } current)
            return true;

        var now = _timeProvider.GetUtcNow();
        long unsettled = 0;
        for (var i = _reservations.Count - 1; i >= 0; i--)
        {
            if (_reservations[i].ExpiresAt <= now)
                _reservations.RemoveAt(i);
            else
                unsettled = SaturatingAdd(unsettled, _reservations[i].EstimatedBytes);
        }

        var reserve = ReserveBytes(current.TotalBytes);
        var needed = SaturatingAdd(reserve, estimate);
        var effectiveAvailable = current.AvailableBytes - unsettled;
        if (effectiveAvailable >= needed)
            return true;

        waitInfo = new MemoryWaitInfo(current.AvailableBytes, current.TotalBytes, needed, _active);
        return false;
    }

    private Reservation? AddReservationLocked(long estimate)
    {
        if (estimate <= 0 || _settleDuration <= TimeSpan.Zero || _readMemory is null)
            return null;
        var reservation = new Reservation(estimate, _timeProvider.GetUtcNow() + _settleDuration);
        _reservations.Add(reservation);
        return reservation;
    }

    private void Release(Reservation? reservation)
    {
        TaskCompletionSource signal;
        lock (_lock)
        {
            if (_active > 0)
                _active--;
            if (reservation is not null)
                _reservations.Remove(reservation);
            signal = SwapSignalLocked();
        }
        signal.TrySetResult();
    }

    private TaskCompletionSource SwapSignalLocked()
    {
        var previous = _changed;
        _changed = NewSignal();
        return previous;
    }

    private static TaskCompletionSource NewSignal() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static long SaturatingAdd(long a, long b) =>
        a > long.MaxValue - b ? long.MaxValue : a + b;

    private sealed class Reservation(long estimatedBytes, DateTimeOffset expiresAt)
    {
        public long EstimatedBytes { get; } = estimatedBytes;
        public DateTimeOffset ExpiresAt { get; } = expiresAt;
    }

    private sealed class Lease(ImageMemoryGate gate, Reservation? reservation) : IDisposable
    {
        private int _released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
                gate.Release(reservation);
        }
    }
}
