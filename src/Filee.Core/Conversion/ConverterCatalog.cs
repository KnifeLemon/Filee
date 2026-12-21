// Holds every registered converter, caches their availability and builds route planners.

namespace Filee.Core.Conversion;

/// <summary>Registry of all converters plus the user's engine priority.</summary>
public sealed class ConverterCatalog
{
    /// <summary>Id of the opt-in Microsoft Word engine (Fase 2, Akurasi Word); see <see cref="UseWordAccuracy"/>.</summary>
    public const string WordComConverterId = "word-com";

    private readonly IReadOnlyList<IConverter> _all;
    private bool _useWordAccuracy;
    private volatile Dictionary<string, EngineStatus>? _statusCache;
    private int _generation;
    private readonly Lock _statusLock = new();
    private IReadOnlyList<string> _priority = [];

    public ConverterCatalog(IEnumerable<IConverter> converters) => _all = converters.ToList();

    /// <summary>Every registered converter, available or not.</summary>
    public IReadOnlyList<IConverter> All => _all;

    /// <summary>Raised after <see cref="Refresh"/>, a priority change, or the Word accuracy toggle.</summary>
    public event EventHandler? Changed;

    /// <summary>
    /// Fase 2 (Akurasi Word, <see cref="Settings.AppSettings.UseWordAccuracy"/>): while on, planners may route Word
    /// documents to PDF through the installed Microsoft Word; while off (the default) that engine is left out of
    /// every planner. The gate has to live here, not in registration: Word's direct DOCX to PDF edge is cheaper
    /// than the two-step rhwp route, so merely registering it would silently make Word the default renderer.
    /// </summary>
    public bool UseWordAccuracy
    {
        get => _useWordAccuracy;
        set
        {
            if (_useWordAccuracy == value)
                return;
            _useWordAccuracy = value;
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>True when the Word engine is registered (Word detected at start-up) and currently usable.</summary>
    public bool WordComAvailable =>
        _all.FirstOrDefault(c => c.Id == WordComConverterId) is { } word && StatusOf(word).IsAvailable;

    /// <summary>
    /// Engine ids in preferred order. Engines earlier in the list win ties.
    /// Engines not listed keep their registration order after the listed ones.
    /// </summary>
    public IReadOnlyList<string> Priority
    {
        get => _priority;
        set
        {
            _priority = value;
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Converters ordered by priority (for display in settings).</summary>
    public IReadOnlyList<IConverter> Ordered =>
        _all.OrderBy(c => PriorityIndex(c)).ThenBy(c => _all.ToList().IndexOf(c)).ToList();

    /// <summary>Cached availability of a converter.</summary>
    public EngineStatus StatusOf(IConverter converter) => Statuses()[converter.Id];

    /// <summary>Re-checks every engine (e.g. after the user changed an engine path).</summary>
    public void Refresh()
    {
        Interlocked.Increment(ref _generation);
        _statusCache = null;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Checks every engine on a background thread, so the first conversion menu doesn't wait for them (some start a
    /// program to read its version). A caller that needs a status meanwhile waits for this check instead of starting
    /// its own.
    /// </summary>
    public Task CheckInBackgroundAsync() => Task.Run(() => Statuses());

    /// <summary>
    /// The statuses, checked once and shared between threads. A <see cref="Refresh"/> during a check makes it check
    /// again, so a result from before a settings change is never kept.
    /// </summary>
    private Dictionary<string, EngineStatus> Statuses()
    {
        if (_statusCache is { } cached)
            return cached;
        lock (_statusLock)
        {
            while (true)
            {
                if (_statusCache is { } done)
                    return done;
                var generation = Volatile.Read(ref _generation);
                // Two converters can share an id (the same engine registered for two steps); they share a status.
                var statuses = _all.GroupBy(c => c.Id).ToDictionary(g => g.Key, g => SafeStatus(g.First()));
                if (generation == Volatile.Read(ref _generation))
                {
                    _statusCache = statuses;
                    return statuses;
                }
            }
        }
    }

    /// <summary>Creates a planner over the currently available converters.</summary>
    public RoutePlanner CreatePlanner() =>
        new(_all.Where(c => StatusOf(c).IsAvailable && MayRoute(c)), c => Math.Min(PriorityIndex(c), 9));

    /// <summary>
    /// A planner like <see cref="CreatePlanner()"/> without one engine: the fallback when that engine failed a
    /// conversion it was routed for (Fase 2: Word failed, so the file is planned again over the rhwp route).
    /// </summary>
    public RoutePlanner CreatePlannerExcluding(string converterId) =>
        new(_all.Where(c => c.Id != converterId && StatusOf(c).IsAvailable && MayRoute(c)),
            c => Math.Min(PriorityIndex(c), 9));

    /// <summary>
    /// Creates a planner that also treats the engines in <paramref name="assumeInstalled"/> as available, to tell
    /// which conversions an optional engine download would enable.
    /// </summary>
    public RoutePlanner CreatePlanner(IReadOnlyCollection<string> assumeInstalled) =>
        new(_all.Where(c => MayRoute(c) && (StatusOf(c).IsAvailable || assumeInstalled.Contains(c.Id))),
            c => Math.Min(PriorityIndex(c), 9));

    /// <summary>Whether planners may use <paramref name="converter"/> now: every engine except Word while Akurasi Word is off.</summary>
    private bool MayRoute(IConverter converter) => _useWordAccuracy || converter.Id != WordComConverterId;

    private int PriorityIndex(IConverter c)
    {
        for (var i = 0; i < _priority.Count; i++)
            if (string.Equals(_priority[i], c.Id, StringComparison.OrdinalIgnoreCase))
                return i;
        return _priority.Count;
    }

    private static EngineStatus SafeStatus(IConverter c)
    {
        try
        {
            return c.GetStatus();
        }
        catch (Exception ex)
        {
            return EngineStatus.Unavailable("engine.reason.error", ex.Message);
        }
    }
}
