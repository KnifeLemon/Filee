// The Shelf's list rules: each file once, order kept, follow or mark on refresh, undo, every change reported to save.

using Filee.Core.Platform;

namespace Filee.Core.Files;

public enum ShelfChangeKind { Add, Remove, Clear, Refresh, Undo }

public sealed record ShelfChange(ShelfChangeKind Kind, int Count);

/// <summary>
/// The files parked on the floating Shelf. Holds references only and never touches the files on disk: Clear, Delete
/// and Undo change just this list. Every change raises <see cref="Changed"/> so the caller saves shelf.json.
/// </summary>
public sealed class Shelf
{
    /// <summary>Upper bound on rows, keeping loading, refresh and rendering bounded for very long sessions.</summary>
    public const int MaxItems = 2000;

    /// <summary>How many removals or clears can be undone.</summary>
    public const int MaxUndoSteps = 20;

    private readonly List<ShelfItem> _items = [];
    private readonly List<IReadOnlyList<ShelfItem>> _undo = [];

    public IReadOnlyList<ShelfItem> Items => _items;

    /// <summary>The rows that still exist on disk and can be dragged out.</summary>
    public IReadOnlyList<ShelfItem> Available => _items.Where(item => !item.Missing).ToList();

    public int Count => _items.Count;
    public bool CanUndo => _undo.Count > 0;

    public event EventHandler<ShelfChange>? Changed;

    /// <summary>Adds paths in order, keeping each file once; an item already there keeps its place and refreshes its bookmark.</summary>
    public int Add(IEnumerable<string> paths, Func<string, string?>? createBookmark = null,
        Func<string, bool>? exists = null)
    {
        var present = _items.Select(item => item.Clone()).ToList();
        var added = 0;
        foreach (var raw in paths)
        {
            if (Normalize(raw) is not { } path || _items.Count >= MaxItems)
                continue;
            if (_items.FirstOrDefault(item => FileSystemPaths.Comparer.Equals(item.Path, path)) is { } existing)
            {
                if (createBookmark is not null)
                    existing.Bookmark = createBookmark(path);
                existing.Missing = !(exists ?? Exists)(path);
                continue;
            }
            _items.Add(new ShelfItem
            {
                Path = path,
                Bookmark = createBookmark?.Invoke(path),
                Missing = !(exists ?? Exists)(path),
            });
            added++;
        }
        if (added > 0)
        {
            Remember(present);
            Changed?.Invoke(this, new ShelfChange(ShelfChangeKind.Add, added));
        }
        else
        {
            // A bookmark or "Missing" refresh on an existing row is a change worth saving too.
            if (!SameRows(present))
                Changed?.Invoke(this, new ShelfChange(ShelfChangeKind.Refresh, 0));
        }
        return added;
    }

    public bool Remove(Guid id) => Remove([id]) > 0;

    /// <summary>Removes rows by id, leaving all files on disk untouched.</summary>
    public int Remove(IEnumerable<Guid> ids)
    {
        var set = ids.ToHashSet();
        var removed = _items.Where(item => set.Contains(item.Id)).ToList();
        if (removed.Count == 0)
            return 0;
        Remember(_items);
        foreach (var item in removed)
            _items.Remove(item);
        Changed?.Invoke(this, new ShelfChange(ShelfChangeKind.Remove, removed.Count));
        return removed.Count;
    }

    public bool Clear()
    {
        if (_items.Count == 0)
            return false;
        Remember(_items);
        var count = _items.Count;
        _items.Clear();
        Changed?.Invoke(this, new ShelfChange(ShelfChangeKind.Clear, count));
        return true;
    }

    /// <summary>
    /// Resolves macOS bookmarks (without UI or mounting) and updates <see cref="ShelfItem.Missing"/> for every row.
    /// A path without a bookmark is checked as it stands: on Windows and Linux a move breaks the reference and the row
    /// shows "Not found" rather than silently vanishing.
    /// </summary>
    public bool Refresh(Func<string, bool>? exists = null, Func<string, string?>? resolveBookmark = null)
    {
        var present = _items.Select(item => item.Clone()).ToList();
        var isThere = exists ?? Exists;
        for (var i = 0; i < _items.Count; i++)
        {
            var item = _items[i];
            if (item.Bookmark is { Length: > 0 } && resolveBookmark is not null)
            {
                if (resolveBookmark(item.Bookmark) is { Length: > 0 } resolved
                    && Normalize(resolved) is { } target
                    && !_items.Take(i).Any(other => FileSystemPaths.Comparer.Equals(other.Path, target)))
                {
                    item.Path = target;
                }
            }
            item.Missing = !isThere(item.Path);
        }
        var changed = !SameRows(present);
        if (changed)
            Changed?.Invoke(this, new ShelfChange(ShelfChangeKind.Refresh, 0));
        return changed;
    }

    /// <summary>Undoes the last add, remove or clear by restoring the list as it was before it.</summary>
    public bool Undo()
    {
        if (_undo.Count == 0)
            return false;
        var previous = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        _items.Clear();
        _items.AddRange(previous.Select(item => item.Clone()));
        Changed?.Invoke(this, new ShelfChange(ShelfChangeKind.Undo, previous.Count));
        return true;
    }

    public ShelfState ToState() => new()
    {
        Version = ShelfState.CurrentVersion,
        Items = _items.Select(item => item.Clone()).ToList(),
    };

    /// <summary>Loads a persisted state, dropping invalid or duplicate rows and respecting <see cref="MaxItems"/>.</summary>
    public void Apply(ShelfState? state)
    {
        _items.Clear();
        _undo.Clear();
        if (state is null)
            return;
        foreach (var item in state.Items)
        {
            if (Normalize(item.Path) is not { } path || _items.Count >= MaxItems
                || _items.Any(existing => FileSystemPaths.Comparer.Equals(existing.Path, path)))
                continue;
            _items.Add(new ShelfItem
            {
                Id = item.Id == Guid.Empty ? Guid.NewGuid() : item.Id,
                Path = path,
                Bookmark = string.IsNullOrWhiteSpace(item.Bookmark) ? null : item.Bookmark,
                AddedAt = item.AddedAt == default ? DateTimeOffset.UtcNow : item.AddedAt,
                Missing = item.Missing,
            });
        }
    }

    private bool SameRows(IReadOnlyList<ShelfItem> before) =>
        before.Count == _items.Count && before.Zip(_items).All(pair =>
            pair.First.Path == pair.Second.Path
            && pair.First.Bookmark == pair.Second.Bookmark
            && pair.First.Missing == pair.Second.Missing);

    private void Remember(IReadOnlyList<ShelfItem> before)
    {
        _undo.Add(before.Select(item => item.Clone()).ToList());
        if (_undo.Count > MaxUndoSteps)
            _undo.RemoveAt(0);
    }

    internal static string? Normalize(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;
        try
        {
            var full = System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(path.Trim()));
            return string.Equals(System.IO.Path.GetPathRoot(full), full, FileSystemPaths.Comparison) ? null : full;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    private static bool Exists(string path)
    {
        try
        {
            return File.Exists(path) || Directory.Exists(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }
}
