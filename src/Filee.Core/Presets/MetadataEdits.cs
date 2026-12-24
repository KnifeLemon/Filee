// What the "Metadata" window changes in a file's metadata, on the conversion it starts (Preset.Metadata): fields given
// a value or removed, the location or everything taken out at once. "Shift dates" gives each file values of its own
// (PerFile), for that job only. Only an engine that writes metadata and nothing else (ConversionEdge.Metadata) applies
// it: Filee's own code when all that is asked is to take out the location or everything (RemovesOnly) and it knows the
// format, otherwise ExifTool; without ExifTool, Filee's own code again for the common fields of the pictures it knows.

using System.Text.RegularExpressions;

namespace Filee.Core.Presets;

public sealed partial class MetadataEdits
{
    private Dictionary<string, List<string>> _set = [];
    private List<string> _remove = [];

    /// <summary>
    /// Fields given a new value, or added: "Group:Tag" (<see cref="IsFieldKey"/>) → its value, one item, or one per
    /// entry of a list (keywords, creators), each whole (a comma inside one is part of it). No items removes the field.
    /// Read leniently: an entry that names no one field, or has no list (a file edited by hand), is left out rather
    /// than written, and so is an item that is missing.
    /// </summary>
    public Dictionary<string, List<string>> Set
    {
        get => _set;
        set => _set = (value ?? []).Where(e => IsFieldKey(e.Key) && e.Value is not null)
            .ToDictionary(e => e.Key, e => e.Value.Where(item => item is not null).ToList());
    }

    /// <summary>Fields removed, "Group:Tag". Read leniently, as <see cref="Set"/>.</summary>
    public List<string> Remove
    {
        get => _remove;
        set => _remove = [.. (value ?? []).Where(key => key is not null && IsFieldKey(key)).Distinct()];
    }

    /// <summary>
    /// Every field that says where the file was made: GPS, and the place fields of XMP, IPTC and QuickTime.
    /// </summary>
    public bool RemoveLocation { get; set; }

    /// <summary>
    /// Everything that can go: the orientation and the colour profile stay (the picture would look different without
    /// them), and so do fields the file's structure holds on to.
    /// </summary>
    public bool RemoveAll { get; set; }

    /// <summary>
    /// Values of each file's own, by its full path ("Shift dates": each photo's new dates), on top of
    /// <see cref="Set"/>. Set per job and never saved or shared: they hold paths. A job with any gives a file it has
    /// none for nothing to write (<see cref="ForFile"/>).
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public Dictionary<string, FileEdits> PerFile { get; set; } = new(Platform.FileSystemPaths.Comparer);

    /// <summary>
    /// Every value set is read back from the copy and must be what was asked (a date as the same date), not only
    /// there: the file's own values (<see cref="ForFile"/>), worked out for it and shown before they are written.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool ExactValues { get; init; }

    /// <summary>
    /// The fields the file must still hold, as they were read, when it is written (<see cref="FileEdits.ReadFields"/>,
    /// given by <see cref="ForFile"/>); null checks nothing.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public FieldsRead? ReadFields { get; init; }

    /// <summary>Nothing to change.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsEmpty => Set.Count == 0 && Remove.Count == 0 && !RemoveLocation && !RemoveAll && PerFile.Count == 0;

    /// <summary>
    /// What is written into <paramref name="path"/>: these edits when there are no values per file, else these with
    /// the file's own (<see cref="PerFile"/>, its values winning), read back exactly (<see cref="ExactValues"/>) and
    /// written only while the file holds the fields they were worked out from (<see cref="ReadFields"/>); null
    /// when the job has values per file but none for it.
    /// </summary>
    public MetadataEdits? ForFile(string path)
    {
        if (PerFile.Count == 0)
            return this;
        if (!PerFile.TryGetValue(Path.GetFullPath(path), out var own))
            return null;
        var set = Set.ToDictionary(e => e.Key, e => e.Value.ToList());
        foreach (var (key, items) in own.Set)
            set[key] = [.. items];
        return new MetadataEdits
        {
            Set = set,
            Remove = [.. Remove],
            RemoveLocation = RemoveLocation,
            RemoveAll = RemoveAll,
            ExactValues = true,
            ReadFields = own.ReadFields,
        };
    }

    /// <summary>The date <paramref name="path"/> gets on disk (<see cref="FileEdits.FileDate"/>).</summary>
    public DateTime? FileDateOf(string path) => PerFile.TryGetValue(Path.GetFullPath(path), out var own) ? own.FileDate : null;

    /// <summary>
    /// True when <paramref name="path"/> is no longer the file its own values were worked out from
    /// (<see cref="FileEdits.ReadAs"/>): another job or app changed it since, and its values would undo that.
    /// </summary>
    public bool ChangedSinceRead(string path) =>
        PerFile.TryGetValue(Path.GetFullPath(path), out var own) && own.ReadAs is { } read && FileVersion.Of(path) != read;

    /// <summary>
    /// Only the location or everything is taken out, no single field changed or removed: what an engine that does
    /// nothing else can write (<see cref="Conversion.ConversionEdge.RemovesOnly"/>).
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool RemovesOnly => (RemoveLocation || RemoveAll) && Set.Count == 0 && Remove.Count == 0 && PerFile.Count == 0;

    /// <summary>
    /// True for one field named by its group and its name ("XMP-dc:Title"), and nothing else: no option, no wildcard,
    /// no second line, no group-less name ExifTool would write wherever it likes.
    /// </summary>
    public static bool IsFieldKey(string key) => FieldKey().IsMatch(key);

    [GeneratedRegex(@"\A[A-Za-z0-9_-]+:[A-Za-z0-9_-]+\z")]
    private static partial Regex FieldKey();

    public MetadataEdits Clone() => new()
    {
        Set = Set.ToDictionary(e => e.Key, e => e.Value.ToList()),
        Remove = [.. Remove],
        RemoveLocation = RemoveLocation,
        RemoveAll = RemoveAll,
        PerFile = new(PerFile.ToDictionary(e => e.Key, e => e.Value.Clone(), PerFile.Comparer), PerFile.Comparer),
        ExactValues = ExactValues,
        ReadFields = ReadFields,
    };
}

/// <summary>One file's own values (<see cref="MetadataEdits.PerFile"/>).</summary>
public sealed class FileEdits
{
    /// <summary>Fields given a value, as <see cref="MetadataEdits.Set"/>, checked when they are written.</summary>
    public Dictionary<string, List<string>> Set { get; init; } = [];

    /// <summary>
    /// The created and modified date (UTC) the file gets on disk once written, over the output rule's "Keep dates";
    /// null leaves them to the rule.
    /// </summary>
    public DateTime? FileDate { get; init; }

    /// <summary>The file as its values were worked out from; null checks nothing.</summary>
    public FileVersion? ReadAs { get; init; }

    /// <summary>
    /// The fields its values were worked out from, as they were read: a file whose fields differ when it is written
    /// was changed since, even with its size and time put back (another job keeping the file's dates); null checks
    /// nothing.
    /// </summary>
    public FieldsRead? ReadFields { get; init; }

    public FileEdits Clone() => new() { Set = Set.ToDictionary(e => e.Key, e => e.Value.ToList()), FileDate = FileDate, ReadAs = ReadAs, ReadFields = ReadFields };
}

/// <summary>
/// Fields of a file as they were read: the <paramref name="Keys"/> asked for ("ExifIFD:DateTimeOriginal") and the
/// <paramref name="Values"/> of those it had, as ExifTool prints them.
/// </summary>
public sealed record FieldsRead(IReadOnlyList<string> Keys, IReadOnlyDictionary<string, string> Values)
{
    /// <summary>True when <paramref name="now"/>, the same keys read again, holds the same fields and values.</summary>
    public bool SameAs(IReadOnlyDictionary<string, string> now) =>
        now.Count == Values.Count && Values.All(e => now.TryGetValue(e.Key, out var value) && value == e.Value);
}

/// <summary>
/// A file as it is at one time: its size and when it was last written (unlike <see cref="Platform.FileStamp"/>, a sort
/// key, a rewrite that keeps the time still shows in the size).
/// </summary>
public readonly record struct FileVersion(long Length, DateTime LastWriteUtc)
{
    /// <summary>The file at <paramref name="path"/> now; null when it isn't there or can't be looked at.</summary>
    public static FileVersion? Of(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists ? new FileVersion(info.Length, info.LastWriteTimeUtc) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }
}
