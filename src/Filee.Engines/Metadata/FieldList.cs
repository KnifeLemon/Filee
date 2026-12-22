// The fields Filee's own reader finds in a file, as MetadataFields. A file can name as many as it likes, so there is a
// limit on them and on their text: what is past it is left out, as what Filee doesn't know is.

using Filee.Core.Presets;

namespace Filee.Engines.Metadata;

internal sealed class FieldList
{
    private const int MaxFields = 20_000;

    /// <summary>The most letters all values have together: less than the window opens.</summary>
    private const int MaxText = 3 * 1024 * 1024;

    private const int LongestName = 128;

    private readonly List<MetadataField> _fields = [];
    private readonly Dictionary<string, int> _keys = new(StringComparer.OrdinalIgnoreCase);
    private long _text;

    /// <summary>Fields can be changed in the part of the file read now.</summary>
    public bool Editable { get; set; }

    public IReadOnlyList<MetadataField> Fields => _fields;

    /// <summary>
    /// Adds a field; the first of a name counts, as in ExifTool's list. One that is in the file in two places can't be
    /// changed: the other would say what it did.
    /// </summary>
    /// <param name="canWrite">Filee's own writer knows how to change it.</param>
    public void Add(string family, string group, string tag, IReadOnlyList<string> items, bool canWrite = false, bool isList = false)
    {
        var key = $"{group}:{tag}";
        var length = items.Sum(i => (long)i.Length);
        if (_keys.TryGetValue(key, out var first))
        {
            _fields[first] = _fields[first] with { Editable = false };
            return;
        }
        if (_fields.Count >= MaxFields || _text + length > MaxText || key.Length > LongestName || !MetadataEdits.IsFieldKey(key))
            return;
        _text += length;
        _keys[key] = _fields.Count;
        _fields.Add(new MetadataField(family, group, tag, items, isList || items.Count > 1 || ExifTool.ListFields.Contains(key),
            canWrite && Editable && ExifTool.IsEditable(family, group, tag, items)));
    }

    public void Add(string family, string group, string tag, string? value, bool canWrite = false)
    {
        if (value is not null)
            Add(family, group, tag, [value], canWrite);
    }
}
