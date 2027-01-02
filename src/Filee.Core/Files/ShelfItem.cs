// One reference on the Shelf: a path to a file or folder that stays on disk, plus an optional macOS bookmark.

using System.Text.Json.Serialization;

namespace Filee.Core.Files;

/// <summary>
/// A file or folder parked on the Shelf. Nothing is copied and nothing is deleted when it leaves: this holds only a
/// reference. <see cref="Bookmark"/> is a base64 CoreFoundation bookmark on macOS, null elsewhere.
/// </summary>
public sealed class ShelfItem
{
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>Absolute path of the file or folder. Updated when a bookmark follows a move or rename.</summary>
    public string Path { get; set; } = "";

    /// <summary>Base64 CoreFoundation bookmark, so a moved or renamed file can be followed on macOS.</summary>
    public string? Bookmark { get; set; }

    public DateTimeOffset AddedAt { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>
    /// True when the last refresh could not find the file or folder (moved without a bookmark, deleted, or drive away).
    /// Such an item stays in the list with its own remove button and is never dragged out silently.
    /// </summary>
    public bool Missing { get; set; }

    [JsonIgnore]
    public string Name
    {
        get
        {
            var trimmed = System.IO.Path.TrimEndingDirectorySeparator(Path);
            return System.IO.Path.GetFileName(trimmed) is { Length: > 0 } name ? name : trimmed;
        }
    }

    /// <summary>The folder holding the item, for the row's subtitle; empty for a root.</summary>
    [JsonIgnore]
    public string Folder
    {
        get
        {
            var trimmed = System.IO.Path.TrimEndingDirectorySeparator(Path);
            return System.IO.Path.GetDirectoryName(trimmed) ?? "";
        }
    }

    /// <summary>The folder's name, for the row's subtitle; the full path is shown in the tooltip.</summary>
    [JsonIgnore]
    public string FolderName
    {
        get
        {
            var folder = Folder;
            return System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(folder)) is { Length: > 0 } name
                ? name : folder;
        }
    }

    public ShelfItem Clone() => new()
    {
        Id = Id,
        Path = Path,
        Bookmark = Bookmark,
        AddedAt = AddedAt,
        Missing = Missing,
    };
}

/// <summary>The on-disk form of <c>shelf.json</c>, kept beside settings.json.</summary>
public sealed class ShelfState
{
    public const int CurrentVersion = 1;

    public int Version { get; set; } = CurrentVersion;
    public List<ShelfItem> Items { get; set; } = [];
}
