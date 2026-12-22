// Reads the fields of an EXIF block, or of a TIFF, that Filee knows (ExifNames), and changes them.
//
// A change never moves what is there: a camera's maker notes count from places of their own, which nobody but the
// camera's maker knows for sure. A new value goes where the old one was when it fits, otherwise to the block's end, and
// so does a directory that gets longer; the old value, and the old directory, are overwritten with zeros. A block whose
// directories don't add up, or whose values share their bytes with what is to change, is refused. The changed block is
// compared with the old one: every other entry has the same value in the same place.

using System.Buffers.Binary;

namespace Filee.Engines.Metadata;

/// <summary>A field of an EXIF directory (IFD0, ExifIFD, GPS) given a value, or, with none, taken out.</summary>
internal sealed record ExifChange(string Group, ExifName Name, string? Text);

internal static class ExifFields
{
    /// <summary>The longest value read.</summary>
    private const int MaxValue = 1024 * 1024;

    /// <summary>The most directories one after another: a TIFF has one for each page.</summary>
    private const int MaxPages = 256;

    // ───────── Reading ─────────

    /// <summary>Adds the fields of <paramref name="tiff"/> to <paramref name="fields"/>.</summary>
    /// <param name="inside">Reads the blocks a directory keeps as a value: XMP, IPTC, Photoshop's, a colour profile.</param>
    public static void Read(TiffReader tiff, FieldList fields, Action<ushort, byte[]> inside, CancellationToken cancellationToken)
    {
        var seen = new HashSet<long>();
        var next = tiff.First;
        for (var page = 0; page < MaxPages && next != 0 && seen.Add(next); page++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var directory = tiff.Directory(next, out next);
            var group = FormattableString.Invariant($"IFD{page}");
            Add(tiff, directory, ExifNames.Image, group, fields, canWrite: page == 0);
            if (directory.ContainsKey(ExifNames.JpegOffset) && tiff.Number(directory, ExifNames.JpegLength) is > 0 and var length)
                fields.Add("EXIF", group, "ThumbnailImage", FormattableString.Invariant($"(Binary data {length} bytes, use -b option to extract)"));
            if (page > 0)
                continue;
            if (tiff.Number(directory, ExifNames.ExifPointer) is { } exif && seen.Add(exif))
            {
                var photo = tiff.Directory(exif);
                Add(tiff, photo, ExifNames.Photo, "ExifIFD", fields, canWrite: true);
                if (tiff.Number(photo, ExifNames.InteropPointer) is { } interop && seen.Add(interop))
                    Add(tiff, tiff.Directory(interop), ExifNames.Interop, "InteropIFD", fields, canWrite: false);
            }
            if (tiff.Number(directory, ExifNames.GpsPointer) is { } gps && seen.Add(gps))
                Add(tiff, tiff.Directory(gps), ExifNames.Gps, "GPS", fields, canWrite: true);
            foreach (var tag in new[] { ExifNames.Xmp, ExifNames.Iptc, ExifNames.Photoshop, ExifNames.Profile })
            {
                if (directory.TryGetValue(tag, out var entry) && tiff.Value(entry, CleanPlan.MaxBlock) is { } block)
                    inside(tag, block);
            }
        }
    }

    private static void Add(TiffReader tiff, Dictionary<ushort, TiffEntry> directory, IReadOnlyList<ExifName> names, string group, FieldList fields, bool canWrite)
    {
        foreach (var entry in directory.Values)
        {
            if (names.FirstOrDefault(n => n.Number == entry.Tag) is not { } name || tiff.Value(entry, MaxValue) is not { } data)
                continue;
            if (name.Form.Print(new ExifValue(entry.Type, entry.Count, data, tiff.BigEndian)) is { } printed)
                fields.Add("EXIF", group, name.Name, [printed.Text], canWrite && printed.Sure && name.Form.CanParse);
        }
    }

    /// <summary>How the field shows <paramref name="text"/> once it is written, or null when it can't hold it.</summary>
    public static string? Shown(ExifName name, string text) =>
        name.Form.Parse(text, true) is { } value && name.Form.Print(value) is { Sure: true } printed ? printed.Text : null;

    // ───────── Changing ─────────

    /// <summary>
    /// True when the block (from its TIFF header) can be changed: its directories all lie in it, each once.
    /// </summary>
    public static bool CanChange(byte[] tiff)
    {
        try
        {
            _ = new Block(tiff);
            return true;
        }
        catch (MetadataRefusedException)
        {
            return false;
        }
    }

    /// <summary>True when the block holds a camera's maker notes.</summary>
    public static bool HasMakerNote(byte[] tiff) => new Block(tiff).Directories.Any(d => d.Entries.Any(e => e.Tag == ExifNames.MakerNote));

    /// <summary>
    /// The block with <paramref name="changes"/>, from its TIFF header; empty when nothing is left in it. An empty
    /// <paramref name="tiff"/> starts a new one. Refuses what can't be changed without touching something else.
    /// </summary>
    public static byte[] Change(byte[] tiff, IReadOnlyList<ExifChange> changes)
    {
        if (tiff.Length == 0 && changes.All(c => c.Text is null))
            return tiff;
        var before = new Block(tiff.Length == 0 ? [.. "MM\0*"u8, 0, 0, 0, 8, 0, 0, 0, 0, 0, 0] : tiff);
        var after = before.With(changes);
        if (after.Length > 0)
            Compare(before, new Block(after), changes);
        else if (before.Directories.Any(d => d.Entries.Any(e => !IsPointer(e.Tag) && !changes.Any(c => c.Group == d.Group && c.Name.Number == e.Tag))))
            throw new MetadataRefusedException("The EXIF would lose other fields.");
        return after;
    }

    /// <summary>Every entry the changes don't name is as it was, its value in the same place.</summary>
    private static void Compare(Block before, Block after, IReadOnlyList<ExifChange> changes)
    {
        var groups = before.Directories.Concat(after.Directories).Select(d => d.Group).Distinct().ToList();
        foreach (var group in groups)
        {
            var isNew = before.Directories.All(d => d.Group != group);
            HashSet<ushort> changed = [.. changes.Where(c => c.Group == group).Select(c => c.Name.Number)];
            List<(ushort, ushort, uint, long, string)> Kept(Block block) =>
            [
                .. block.Directories.Where(d => d.Group == group).SelectMany(d => d.Entries)
                    .Where(e => !changed.Contains(e.Tag) && !IsPointer(e.Tag) && !(isNew && e.Tag is ExifNames.ExifVersion or 0))
                    .Select(e => (e.Tag, e.Type, e.Count, e.Inline ? 0 : e.Value, Convert.ToHexString(block.Bytes(e)))),
            ];
            if (!Kept(before).SequenceEqual(Kept(after)))
                throw new MetadataRefusedException("Another field of the EXIF would change.");
        }
    }

    private static bool IsPointer(ushort tag) => tag is ExifNames.ExifPointer or ExifNames.GpsPointer;

    private sealed record Entry(ushort Tag, ushort Type, uint Count, int At, long Value, long Size)
    {
        public bool Inline => Size <= 4;
    }

    /// <param name="Link">Where the four bytes are that say where the directory is.</param>
    /// <param name="HasNext">
    /// The four bytes behind the entries say where the next directory is. Only the first directories have them for sure:
    /// behind the others some writers leave them out, and other data starts there.
    /// </param>
    private sealed record Directory(string Group, int Link, int At, List<Entry> Entries, bool HasNext)
    {
        public int Length => 2 + Entries.Count * 12 + (HasNext ? 4 : 0);
    }

    /// <summary>An EXIF block read whole, or refused.</summary>
    private sealed class Block
    {
        private const int MaxDirectories = 64, MaxEntries = 4096;

        private readonly byte[] _data;
        private readonly bool _big;

        /// <summary>What lies where: the header, the directories, the values, the thumbnail.</summary>
        private readonly List<FileRange> _taken = [new FileRange(0, 8)];

        public Block(byte[] data)
        {
            _data = data;
            if (!ExifPlaces.IsTiff(data) || data.Length < 8)
                throw Unreadable();
            _big = data[0] == 'M';
            var seen = new HashSet<long>();
            var waiting = new Queue<(string Group, int Link)>();
            waiting.Enqueue(("IFD0", 4));
            var chain = 0;
            while (waiting.TryDequeue(out var next))
            {
                var at = U32(next.Link);
                // Pointed at twice, or no end: to change one would change the other.
                if (!seen.Add(at) || seen.Count > MaxDirectories)
                    throw Unreadable();
                var directory = ReadDirectory(next.Group, next.Link, at, out var link);
                Directories.Add(directory);
                foreach (var entry in directory.Entries.Where(e => e.Tag is ExifNames.ExifPointer or ExifNames.GpsPointer or ExifNames.InteropPointer or ExifNames.SubDirectories))
                {
                    if (entry.Type is not (4 or 13) || entry.Count == 0 || entry.Count > MaxDirectories || entry.Count > 1 && entry.Tag != ExifNames.SubDirectories || !Holds(entry))
                        throw Unreadable();
                    for (var i = 0; i < entry.Count; i++)
                    {
                        // Nought: a camera's way to say it has none.
                        if (U32(entry.Value + i * 4) == 0)
                            continue;
                        waiting.Enqueue((entry.Tag switch
                        {
                            ExifNames.ExifPointer when next.Group == "IFD0" => "ExifIFD",
                            ExifNames.GpsPointer when next.Group == "IFD0" => "GPS",
                            var tag => FormattableString.Invariant($"{next.Group}/{tag}.{i}"),
                        }, (int)entry.Value + i * 4));
                    }
                }
                if (directory.HasNext && U32(link) is not 0 and var following)
                {
                    if (following + 2 > _data.Length)
                        throw Unreadable();
                    waiting.Enqueue((FormattableString.Invariant($"IFD{++chain}"), link));
                }
            }
        }

        public List<Directory> Directories { get; } = [];

        public byte[] Bytes(Entry entry) => Holds(entry) ? _data.AsSpan((int)entry.Value, (int)entry.Size).ToArray() : [];

        private bool Holds(Entry entry) => entry.Size > 0 && entry.Value + entry.Size <= _data.Length;

        private Directory ReadDirectory(string group, int pointer, long at, out int link)
        {
            if (at < 8 || at + 2 > _data.Length)
                throw Unreadable();
            var count = U16((int)at);
            var end = at + 2 + count * 12L;
            if (count > MaxEntries || end > _data.Length)
                throw Unreadable();
            var hasNext = end + 4 <= _data.Length && group.StartsWith("IFD", StringComparison.Ordinal) && !group.Contains('/');
            link = (int)end;
            var entries = new List<Entry>(count);
            for (var entry = (int)at + 2; entry < end; entry += 12)
            {
                var type = U16(entry + 2);
                var values = U32(entry + 4);
                var size = TiffReader.SizeOf(type) * (long)values;
                entries.Add(new Entry(U16(entry), type, values, entry, size <= 4 ? entry + 8 : U32(entry + 8), size));
            }
            var directory = new Directory(group, pointer, (int)at, entries, hasNext);
            _taken.Add(new FileRange(at, directory.Length));
            _taken.AddRange(entries.Where(e => !e.Inline && Holds(e)).Select(e => new FileRange(e.Value, e.Size)));
            if (entries.Find(e => e.Tag == ExifNames.JpegOffset) is { Size: 4 } from && entries.Find(e => e.Tag == ExifNames.JpegLength) is { Size: 4 } length)
                _taken.Add(new FileRange(U32((int)from.Value), U32((int)length.Value)));
            return directory;
        }

        /// <summary>Refuses to write over bytes that something else than the one who gives them up points at.</summary>
        private void MustBeAlone(FileRange range)
        {
            if (_taken.Count(r => r.Overlaps(range)) > 1)
                throw new MetadataRefusedException("Fields of the EXIF share their place.");
        }

        public byte[] With(IReadOnlyList<ExifChange> changes)
        {
            var data = new List<byte>(_data);
            var entries = Directories.Where(d => d.Group is "IFD0" or "ExifIFD" or "GPS").ToDictionary(d => d.Group, d => (List<byte[]>)[.. d.Entries.Select(e => _data.AsSpan(e.At, 12).ToArray())]);
            // The first directory last: it points at the others.
            foreach (var group in new[] { "GPS", "ExifIFD", "IFD0" })
            {
                var here = changes.Where(c => c.Group == group).ToList();
                var old = Directories.Find(d => d.Group == group);
                if (old is null && here.TrueForAll(c => c.Text is null))
                    continue;
                if (!entries.TryGetValue(group, out var table))
                {
                    entries[group] = table = [];
                    // What the standard asks of a new one.
                    if (group == "ExifIFD")
                        Put(table, ExifNames.ExifVersion, ExifValue.Raw(ExifValue.Undefined, "0232"u8.ToArray()));
                    else if (group == "GPS")
                        Put(table, 0, ExifValue.Raw(ExifValue.Byte, [2, 3, 0, 0]));
                }
                foreach (var change in here)
                {
                    var tag = change.Name.Number;
                    var there = old?.Entries.Where(e => e.Tag == tag).ToList() ?? [];
                    if (there.Count > 1)
                        throw new MetadataRefusedException($"The EXIF has {change.Name.Name} twice.");
                    var place = there is [{ Inline: false } entry] && Holds(entry) ? new FileRange(entry.Value, entry.Size) : default;
                    if (place.Length > 0)
                    {
                        MustBeAlone(place);
                        Clear(data, place);
                    }
                    table.RemoveAll(e => U16(e, 0) == tag);
                    if (change.Text is null)
                        continue;
                    Put(table, tag, change.Name.Form.Parse(change.Text, _big) ?? throw new MetadataRefusedException($"{group}:{change.Name.Name} can't be “{change.Text}”."), place);
                }
                PlaceTable(group, old, table);
            }
            return entries["IFD0"].Count == 0 && Directories.TrueForAll(d => d.Group is "IFD0" or "ExifIFD" or "GPS") ? [] : [.. data];

            void Put(List<byte[]> table, ushort tag, ExifValue value, FileRange place = default)
            {
                var entry = new byte[12];
                U16(entry, 0, tag);
                U16(entry, 2, value.Type);
                U32(entry, 4, value.Count);
                if (value.Data.Length <= 4)
                {
                    value.Data.CopyTo(entry, 8);
                }
                else
                {
                    U32(entry, 8, value.Data.Length <= place.Length ? Write(value.Data, (int)place.Start) : Append(value.Data));
                }
                var at = table.FindIndex(e => U16(e, 0) > tag);
                table.Insert(at < 0 ? table.Count : at, entry);
            }

            uint Write(byte[] bytes, int at)
            {
                for (var i = 0; i < bytes.Length; i++)
                    data[at + i] = bytes[i];
                return (uint)at;
            }

            uint Append(byte[] bytes)
            {
                if (data.Count % 2 != 0)
                    data.Add(0);
                data.AddRange(bytes);
                return (uint)(data.Count - bytes.Length);
            }

            void PlaceTable(string group, Directory? old, List<byte[]> table)
            {
                var count = new byte[2];
                U16(count, 0, (ushort)table.Count);
                byte[] bytes = [.. count, .. table.SelectMany(e => e)];
                var place = old is null ? default : new FileRange(old.At, old.Length);
                if (old is not null && table.Count == old.Entries.Count)
                {
                    // As long as before: over its own entries.
                    Write(bytes, old.At);
                    return;
                }
                bytes = [.. bytes, .. old is { HasNext: true } ? _data.AsSpan(old.At + old.Length - 4, 4) : new byte[4]];
                if (table.Count == 0 && group != "IFD0")
                {
                    // An empty directory is none.
                    MustBeAlone(place);
                    Clear(data, place);
                    entries["IFD0"].RemoveAll(e => U16(e, 0) == PointerOf(group));
                    return;
                }
                uint at;
                if (old is not null)
                {
                    MustBeAlone(place);
                    Clear(data, place);
                }
                if (bytes.Length <= place.Length)
                {
                    at = Write(bytes, (int)place.Start);
                }
                else
                {
                    // The last thing in the block gets longer where it is.
                    if (place.Length > 0 && place.End == data.Count)
                        data.RemoveRange((int)place.Start, (int)place.Length);
                    at = Append(bytes);
                }
                if (group == "IFD0")
                {
                    var header = new byte[4];
                    U32(header, 0, at);
                    Write(header, 4);
                    return;
                }
                var first = entries["IFD0"];
                first.RemoveAll(e => U16(e, 0) == PointerOf(group));
                Put(first, PointerOf(group), ExifValue.Numbers(ExifValue.Long, _big, at));
            }
        }

        private static ushort PointerOf(string group) => group == "GPS" ? ExifNames.GpsPointer : ExifNames.ExifPointer;

        private static void Clear(List<byte> data, FileRange range)
        {
            for (var at = (int)range.Start; at < range.End; at++)
                data[at] = 0;
        }

        private ushort U16(int at) => U16(_data, at);

        private uint U32(long at) => _big ? BinaryPrimitives.ReadUInt32BigEndian(_data.AsSpan((int)at)) : BinaryPrimitives.ReadUInt32LittleEndian(_data.AsSpan((int)at));

        private ushort U16(byte[] bytes, int at) => _big ? BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(at)) : BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(at));

        private void U16(byte[] bytes, int at, ushort value)
        {
            if (_big)
                BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(at), value);
            else
                BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(at), value);
        }

        private void U32(byte[] bytes, int at, uint value)
        {
            if (_big)
                BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(at), value);
            else
                BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(at), value);
        }

        private static MetadataRefusedException Unreadable() => new("The file's EXIF can't be read.");
    }
}
