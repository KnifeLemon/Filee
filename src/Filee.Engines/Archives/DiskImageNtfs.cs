// Reads NTFS volumes (a Windows disk image, an external drive's), written from the structures Microsoft publishes for
// them (the master file table pages of the Windows developer documentation, [MS-FSCC] for reparse points and
// attributes). Only what reading the files needs; the log is not replayed (an image taken from a running system reads
// as it was last written). Everything is little endian.
//
//   Boot sector: "NTFS    " at 3, bytes per sector u16 at 11, sectors per cluster at 13 (over 128: 1 << (256 - n)),
//     sectors of the volume u64 at 0x28, first cluster of the master file table u64 at 0x30, size of a file record at
//     0x40 (signed: clusters, or 1 << -n bytes).
//   File record ("FILE"): update sequence offset u16 at 4 and count u16 at 6, sequence number u16 at 0x10, first
//     attribute u16 at 0x14, flags u16 at 0x16 (1 in use, 2 folder), bytes used u32 at 0x18, base record u64 at 0x20
//     (0: this is one). Fixups: the last two bytes of every 512 hold the update sequence number and their own are in
//     the array after it. A file reference is a record number (48 bits) and the sequence number it had (16 bits).
//   Attribute: type u32 at 0 (0xFFFFFFFF ends the record), length u32 at 4, non-resident at 8, name length at 9 and
//     offset u16 at 10, flags u16 at 12 (0x00FF compression: 1 LZNT1; 0x4000 encrypted; 0x8000 sparse). Resident: value
//     length u32 at 16, value offset u16 at 20. Non-resident: first and last cluster of the file it maps u64 at 16
//     and 24, runs offset u16 at 32, compression unit (1 << n clusters) at 34, size u64 at 48, valid size u64 at 56
//     (after which the data reads as zeros). Runs: a byte with the sizes of the two numbers that follow, the count of
//     clusters and the signed step from the run before (none: a hole), 0 at the end.
//   Attributes read: 0x10 times and flags (changed u64 at 8), 0x20 the list of a file's further records (entries of
//     type u32, length u16 at 4, first cluster u64 at 8, record u64 at 16), 0x30 name (parent folder u64 at 0, length
//     at 64, kind at 65 with 2 for DOS 8.3 names, UTF-16 from 66), 0x60 the volume's label (in record 3), 0x80 data,
//     0xB0 the table's bitmap, 0xC0 reparse point (tag u32 at 0).
//   Compressed data comes in units (16 clusters): all of a unit's clusters there: as it is; none: zeros; fewer: LZNT1
//     (Lznt1), the rest being a hole.
//
// The whole table is read once in order, so folders come from each file's own parent reference (record and sequence
// number) and the folders' indexes, which could point anywhere, are not needed. A file has one entry per hard link
// (its DOS name only when it has no other). Left out: the file system's own files (records 0 to 15 and what lies
// below them), deleted records, every data stream but the unnamed one, symbolic links, junctions, sockets and the like,
// and cloud files whose content was never on the disk. An encrypted (EFS) file refuses the volume like every encrypted
// archive; files packed by Windows' system compression are read by WofStream; deduplicated ones refuse it. Files whose folder is gone
// (chkdsk would find them) go into "found.000", so none is lost quietly.
//
// Record sizes, attributes, run lists and references are checked against the record, the table and the volume; the
// table against a number of records, the attribute lists together against a size, an attribute list's records against
// the file they must point back to, folders against a depth and loops (folders no path from the root reaches). A file's
// runs are read when the file is.

using System.Buffers.Binary;
using System.Text;

namespace Filee.Engines.Archives;

/// <summary>One NTFS volume, read in-process.</summary>
internal sealed class DiskImageNtfs
{
    private const int MaxDepth = 128;

    /// <summary>Records of the file table that are looked at: a drive with a million files has far fewer.</summary>
    private const long MaxRecords = 8_000_000;

    /// <summary>What Windows allows one attribute list, and what all lists of a volume may hold together.</summary>
    private const int MaxListBytes = 256 * 1024;

    private const long MaxListsBytes = 1024L * 1024 * 1024;

    private const int MaxClusterSize = 2 * 1024 * 1024;
    private const int MaxUnitSize = 1024 * 1024;
    private const int Stride = 512;

    private const uint VolumeRecord = 3, RootRecord = 5, FirstUserRecord = 16;

    private const uint StandardInformation = 0x10, AttributeList = 0x20, FileName = 0x30, VolumeName = 0x60, DataAttribute = 0x80,
        Bitmap = 0xB0, ReparsePoint = 0xC0, EndOfAttributes = 0xFFFFFFFF;

    /// <summary>Where files whose folder is gone end up, as chkdsk calls it.</summary>
    private const string LostFolder = "found.000";

    private const long Hole = -1;

    /// <summary>The reparse point and the stream of a file Windows compressed in place.</summary>
    private const uint SystemCompressed = 0x80000017;

    private const string CompressedStream = "WofCompressedData";

    private readonly Stream _volume;
    private readonly string _name;
    private readonly int _clusterSize;
    private readonly long _clusters;
    private readonly int _recordSize;
    private readonly long _records;
    private readonly List<Run> _tableRuns = [];
    private byte[]? _bitmap;
    private long _listBytes;

    /// <summary>The volume's label, if it has one.</summary>
    public string? Label { get; }

    /// <summary>An NTFS boot sector.</summary>
    public static bool Detect(ReadOnlySpan<byte> sector) => sector.Length >= 512 && sector.Slice(3, 8).SequenceEqual("NTFS    "u8);

    public DiskImageNtfs(Stream volume, string archiveName)
    {
        _volume = volume;
        _name = archiveName;
        var boot = DiskImagePartitions.ReadAt(volume, 0, 512);
        if (!Detect(boot))
            throw Damaged("invalid NTFS boot sector");
        int sector = BinaryPrimitives.ReadUInt16LittleEndian(boot.AsSpan(11));
        int perCluster = boot[13];
        var clusterSize = perCluster <= 128 ? (long)sector * perCluster : (long)sector << Math.Min(256 - perCluster, 24);
        var sectors = BinaryPrimitives.ReadInt64LittleEndian(boot.AsSpan(0x28));
        var table = BinaryPrimitives.ReadInt64LittleEndian(boot.AsSpan(0x30));
        if (sector is < 512 or > 4096 || !long.IsPow2(sector) || !long.IsPow2(clusterSize) || clusterSize > MaxClusterSize
            || sectors <= 0 || sectors > long.MaxValue / sector)
            throw Damaged("invalid NTFS boot sector");
        _clusterSize = (int)clusterSize;
        _clusters = sectors * sector / clusterSize;
        int recordClusters = (sbyte)boot[0x40];
        var recordSize = recordClusters < 0 ? 1L << Math.Min(-recordClusters, 30) : recordClusters * clusterSize;
        if (recordSize is < 512 or > 4096 || !long.IsPow2(recordSize) || table <= 0 || table >= _clusters)
            throw Damaged("invalid NTFS boot sector");
        _recordSize = (int)recordSize;
        _records = MapTable(table);
        Label = ReadLabel();
    }

    private Exception Damaged(string detail) => ArchiveSafety.Damaged(_name, detail);

    // ───────── Records and attributes ─────────

    /// <summary>One attribute of a file record.</summary>
    private readonly record struct Attribute(uint Type, byte[] Record, int At, int Length)
    {
        private ReadOnlySpan<byte> Span => Record.AsSpan(At, Length);
        public bool NonResident => Span[8] != 0;
        public bool Named => Span[9] != 0;

        public bool IsNamed(string name) =>
            BinaryPrimitives.ReadUInt16LittleEndian(Span[10..]) is var at && Span[9] == name.Length && at + name.Length * 2 <= Length
            && Encoding.Unicode.GetString(Span.Slice(at, name.Length * 2)) == name;

        public ushort Flags => BinaryPrimitives.ReadUInt16LittleEndian(Span[12..]);
        public bool Encrypted => (Flags & 0x4000) != 0;
        public int Compression => Flags & 0xFF;

        // Non-resident ones (their length was checked to hold these).
        public long FirstCluster => BinaryPrimitives.ReadInt64LittleEndian(Span[16..]);
        public long LastCluster => BinaryPrimitives.ReadInt64LittleEndian(Span[24..]);
        public int RunsOffset => BinaryPrimitives.ReadUInt16LittleEndian(Span[32..]);
        public int UnitShift => Span[34];
        public long Size => BinaryPrimitives.ReadInt64LittleEndian(Span[48..]);
        public long Valid => BinaryPrimitives.ReadInt64LittleEndian(Span[56..]);
    }

    /// <summary>The attributes of a record, each inside it.</summary>
    private List<Attribute> Attributes(byte[] record)
    {
        var result = new List<Attribute>();
        var used = (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(record.AsSpan(0x18)), (uint)record.Length);
        int at = BinaryPrimitives.ReadUInt16LittleEndian(record.AsSpan(0x14));
        while (true)
        {
            if (at < 0x28 || at + 4 > used)
                throw Damaged("a file record's attributes are out of bounds");
            var type = BinaryPrimitives.ReadUInt32LittleEndian(record.AsSpan(at));
            if (type == EndOfAttributes)
                return result;
            var length = at + 24 > used ? 0 : BinaryPrimitives.ReadUInt32LittleEndian(record.AsSpan(at + 4));
            if (length < 24 || length > used - at || record[at + 8] != 0 && length < 64)
                throw Damaged("a file record's attributes are out of bounds");
            result.Add(new Attribute(type, record, at, (int)length));
            at += (int)length;
        }
    }

    /// <summary>A resident attribute's value.</summary>
    private ReadOnlySpan<byte> Value(Attribute attribute)
    {
        var span = attribute.Record.AsSpan(attribute.At, attribute.Length);
        var length = BinaryPrimitives.ReadUInt32LittleEndian(span[16..]);
        int offset = BinaryPrimitives.ReadUInt16LittleEndian(span[20..]);
        if (offset > span.Length || length > span.Length - offset)
            throw Damaged("an attribute's value is out of bounds");
        return span.Slice(offset, (int)length);
    }

    /// <summary>An attribute's value wherever it lies, of at most <paramref name="limit"/> bytes.</summary>
    private byte[] Value(Attribute attribute, long limit)
    {
        if (!attribute.NonResident)
            return Value(attribute).ToArray();
        var data = Map([attribute]);
        if (data.Size > limit)
            throw Damaged("an attribute is larger than NTFS allows");
        var bytes = new byte[data.Size];
        using var stream = new FileData(this, data);
        stream.ReadExactly(bytes);
        return bytes;
    }

    /// <summary>
    /// Puts back the bytes the update sequence replaced; false when the record is not one, or was only partly written.
    /// </summary>
    private bool Fix(byte[] record)
    {
        if (!record.AsSpan(0, 4).SequenceEqual("FILE"u8))
            return false;
        int offset = BinaryPrimitives.ReadUInt16LittleEndian(record.AsSpan(4));
        int count = BinaryPrimitives.ReadUInt16LittleEndian(record.AsSpan(6));
        if (count != _recordSize / Stride + 1 || offset < 0x28 || offset + count * 2 > Stride - 2)
            return false;
        var number = BinaryPrimitives.ReadUInt16LittleEndian(record.AsSpan(offset));
        for (var i = 1; i < count; i++)
        {
            var end = record.AsSpan(i * Stride - 2, 2);
            if (BinaryPrimitives.ReadUInt16LittleEndian(end) != number)
                return false;
            record.AsSpan(offset + i * 2, 2).CopyTo(end);
        }
        return true;
    }

    private static bool InUse(byte[] record) => (record[0x16] & 1) != 0;

    private static ushort Sequence(byte[] record) => BinaryPrimitives.ReadUInt16LittleEndian(record.AsSpan(0x10));

    /// <summary>The record a reference names, and the sequence number it must have.</summary>
    private static (long Record, ushort Sequence) Reference(ReadOnlySpan<byte> bytes)
    {
        var value = BinaryPrimitives.ReadUInt64LittleEndian(bytes);
        return ((long)(value & 0xFFFF_FFFF_FFFF), (ushort)(value >> 48));
    }

    private byte[] ReadRecord(long number)
    {
        var record = new byte[_recordSize];
        ReadRuns(_tableRuns, number * _recordSize, record);
        if (!Fix(record))
            throw Damaged("a file record is broken");
        return record;
    }

    /// <summary>
    /// A file's records: <paramref name="record"/>, its base record, and those its attribute list names, each of which
    /// must point back at it.
    /// </summary>
    private List<byte[]> Pieces(long number, byte[] record, List<Attribute> attributes)
    {
        var pieces = new List<byte[]> { record };
        var at = attributes.FindIndex(a => a.Type == AttributeList);
        if (at < 0)
            return pieces;
        var list = Value(attributes[at], MaxListBytes);
        if ((_listBytes += list.Length) > MaxListsBytes)
            throw Damaged("its attribute lists lead in circles");
        var seen = new HashSet<long> { number };
        foreach (var (_, _, target, sequence) in ListEntries(list))
        {
            if (seen.Add(target))
                pieces.Add(ReadPiece(number, record, target, sequence, _records));
        }
        return pieces;
    }

    /// <summary>The entries of an attribute list: type, first cluster, record and its sequence number.</summary>
    private List<(uint Type, long FirstCluster, long Record, ushort Sequence)> ListEntries(ReadOnlySpan<byte> list)
    {
        var result = new List<(uint, long, long, ushort)>();
        for (var at = 0; at + 24 <= list.Length;)
        {
            var entry = list[at..];
            int length = BinaryPrimitives.ReadUInt16LittleEndian(entry[4..]);
            if (length < 24 || length > entry.Length)
                throw Damaged("an attribute list is out of bounds");
            var (record, sequence) = Reference(entry[16..]);
            result.Add((BinaryPrimitives.ReadUInt32LittleEndian(entry), BinaryPrimitives.ReadInt64LittleEndian(entry[8..]), record, sequence));
            at += length;
        }
        return result;
    }

    /// <summary>One further record of the file <paramref name="number"/>.</summary>
    /// <param name="records">How many records of the table are known.</param>
    private byte[] ReadPiece(long number, byte[] record, long target, ushort sequence, long records)
    {
        if (target >= records)
            throw Damaged("an attribute list points outside the file table");
        var piece = ReadRecord(target);
        if (!InUse(piece) || Sequence(piece) != sequence || Reference(piece.AsSpan(0x20)) != (number, Sequence(record)))
            throw Damaged("an attribute list names a record of another file");
        return piece;
    }

    // ───────── The file table ─────────

    /// <summary>
    /// Finds the table's own clusters from its first record, and the further records its attribute list names (each in
    /// the part already found); returns how many records it holds.
    /// </summary>
    private long MapTable(long cluster)
    {
        var first = new byte[_recordSize];
        ReadCluster(cluster, 0, first);
        if (!Fix(first) || !InUse(first))
            throw Damaged("the file table's first record is broken");
        var attributes = Attributes(first);
        var data = attributes.FindAll(a => a.Type == DataAttribute && !a.Named);
        if (data.Count != 1 || !data[0].NonResident || data[0].FirstCluster != 0 || data[0].Compression != 0)
            throw Damaged("the file table's first record is broken");
        var size = Math.Min(data[0].Size, data[0].Valid);
        var mapped = AddRuns(data[0], 0, _tableRuns);
        if (size < (RootRecord + 1) * _recordSize || size > _clusters * _clusterSize)
            throw Damaged("the file table's size is out of bounds");
        if (size / _recordSize > MaxRecords)
            throw ArchiveSafety.Oversized(_name, $"its file table holds more than {MaxRecords:N0} records");
        var at = attributes.FindIndex(a => a.Type == AttributeList);
        if (at >= 0)
        {
            foreach (var (type, firstCluster, target, sequence) in ListEntries(Value(attributes[at], MaxListBytes)))
            {
                if (type != DataAttribute || firstCluster == 0 || mapped * _clusterSize >= size)
                    continue;
                var piece = ReadPiece(0, first, target, sequence, mapped * _clusterSize / _recordSize);
                if (Attributes(piece).Find(a => a.Type == DataAttribute && !a.Named) is not { Record: not null, NonResident: true } part)
                    throw Damaged("the file table's attribute list is broken");
                mapped = AddRuns(part, mapped, _tableRuns);
            }
        }
        if (mapped * _clusterSize < size)
            throw Damaged("the file table's clusters end before its size");
        return size / _recordSize;
    }

    /// <summary>Whether the table counts a record as used (or doesn't say).</summary>
    private bool InBitmap(long number)
    {
        if (_bitmap is null)
        {
            var record = ReadRecord(0);
            var bitmap = Pieces(0, record, Attributes(record)).SelectMany(Attributes).Where(a => a.Type == Bitmap && !a.Named).ToList();
            _bitmap = bitmap.Count == 1 ? Value(bitmap[0], MaxRecords / 8 + _clusterSize) : [];
        }
        return number / 8 >= _bitmap.Length || (_bitmap[number / 8] >> (int)(number % 8) & 1) != 0;
    }

    private string? ReadLabel()
    {
        var label = Attributes(ReadRecord(VolumeRecord)).Find(a => a.Type == VolumeName);
        if (label.Record is null || label.NonResident)
            return null;
        var text = Encoding.Unicode.GetString(Value(label)).Trim();
        return text.Length > 0 && !text.Any(char.IsControl) ? text : null;
    }

    /// <summary>What the table says of a file or folder.</summary>
    private sealed record Item(ushort Sequence, bool IsFolder, bool IsLink, long Size, DateTime? Modified);

    /// <summary>One name of a file in its folder.</summary>
    private readonly record struct Child(uint Record, string Name, ushort ParentSequence);

    /// <summary>
    /// The files and folders below the root, their paths under <paramref name="prefix"/> ("" for the top), counted
    /// against <paramref name="nodes"/>' limit.
    /// </summary>
    public void Walk(string prefix, List<DiskImageNode> nodes, NameTally names, CancellationToken cancellationToken)
    {
        var (items, children) = ReadTable(names, cancellationToken);
        var visited = new HashSet<uint>();
        if (!items.TryGetValue(RootRecord, out var root) || !root.IsFolder)
            throw Damaged("the root is not a folder");

        // What lies below a folder; with a null path only marked as seen (below the file system's own folders and
        // junctions).
        void Below(uint start, string? startPath)
        {
            var stack = new Stack<(uint Folder, string? Path, int Depth)>();
            if (!visited.Add(start))
                throw Damaged("its folders form a loop");
            stack.Push((start, startPath, 0));
            while (stack.TryPop(out var at))
            {
                cancellationToken.ThrowIfCancellationRequested();
                foreach (var child in children.GetValueOrDefault(at.Folder) ?? [])
                {
                    if (child.ParentSequence != items[at.Folder].Sequence)
                        continue; // its folder is gone, this one has its record now
                    var item = items[child.Record];
                    var path = at.Path is null ? null : at.Path.Length == 0 ? child.Name : at.Path + "/" + child.Name;
                    if (item.IsFolder)
                    {
                        if (at.Depth >= MaxDepth)
                            throw Damaged("the folders are nested too deeply");
                        if (!visited.Add(child.Record))
                            throw Damaged("its folders form a loop");
                        stack.Push((child.Record, item.IsLink ? null : path, at.Depth + 1));
                    }
                    if (path is not null)
                        Add(child.Record, item, path);
                }
            }
        }

        void Add(uint number, Item item, string path)
        {
            if (nodes.Count >= ArchiveSafety.EntryLimit)
                throw ArchiveSafety.TooManyEntries(_name);
            names.Add(path);
            nodes.Add(item.IsLink ? new DiskImageNode(path, false, true, 0, item.Modified, null)
                : item.IsFolder ? new DiskImageNode(path, true, false, 0, item.Modified, null)
                : new DiskImageNode(path, false, false, item.Size, item.Modified, () => Open(number)));
        }

        Below(RootRecord, prefix);
        foreach (var system in items.Keys.Where(n => n < FirstUserRecord && n != RootRecord).ToList())
        {
            if (!visited.Contains(system))
                Below(system, null);
        }

        // Files whose folder is gone, or not the one they were in any more.
        var lost = prefix.Length == 0 ? LostFolder : prefix + "/" + LostFolder;
        var found = false;
        foreach (var (parent, list) in children)
        {
            var folder = items.GetValueOrDefault(parent);
            foreach (var child in list)
            {
                if (folder is { IsFolder: true } && folder.Sequence == child.ParentSequence)
                    continue;
                if (!found)
                    nodes.Add(new DiskImageNode(lost, true, false, 0, null, null));
                found = true;
                var item = items[child.Record];
                Add(child.Record, item, lost + "/" + child.Name);
                if (item.IsFolder)
                    Below(child.Record, item.IsLink ? null : lost + "/" + child.Name);
            }
        }
        if (children.Any(c => !visited.Contains(c.Key) && items.GetValueOrDefault(c.Key) is { IsFolder: true }
                              && c.Value.Any(child => child.ParentSequence == items[c.Key].Sequence)))
            throw Damaged("its folders form a loop");
    }

    /// <summary>Every file and folder of the table by record number, and every name by the folder it lies in.</summary>
    private (Dictionary<uint, Item> Items, Dictionary<uint, List<Child>> Children) ReadTable(NameTally names, CancellationToken cancellationToken)
    {
        var items = new Dictionary<uint, Item>();
        var children = new Dictionary<uint, List<Child>>();
        var links = 0;
        var perRead = Math.Max(1, (1 << 20) / _recordSize);
        var chunk = new byte[perRead * _recordSize];
        for (long start = 0; start < _records; start += perRead)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var count = (int)Math.Min(perRead, _records - start);
            ReadRuns(_tableRuns, start * _recordSize, chunk.AsSpan(0, count * _recordSize));
            for (var i = 0; i < count; i++)
            {
                var number = (uint)(start + i);
                var record = chunk.AsSpan(i * _recordSize, _recordSize);
                if (record[..4].SequenceEqual("FILE"u8) && (record[0x16] & 1) == 0)
                    continue; // deleted
                var own = record.ToArray();
                if (!Fix(own))
                {
                    if (record.IndexOfAnyExcept((byte)0) >= 0 && InBitmap(number))
                        throw Damaged("a file record is broken");
                    continue; // never used
                }
                if (BinaryPrimitives.ReadUInt64LittleEndian(own.AsSpan(0x20)) != 0)
                    continue; // a further record of another file
                if (items.Count > ArchiveSafety.EntryLimit + (int)FirstUserRecord)
                    throw ArchiveSafety.TooManyEntries(_name);
                if (number < FirstUserRecord && number != RootRecord)
                {
                    items[number] = new Item(Sequence(own), (own[0x16] & 2) != 0, false, 0, null);
                    continue;
                }
                var (item, ownNames) = ReadItem(number, own);
                items[number] = item;
                if (number == RootRecord)
                    continue; // its name is "." in itself
                foreach (var (parent, child) in ownNames)
                {
                    if (++links > ArchiveSafety.EntryLimit)
                        throw ArchiveSafety.TooManyEntries(_name);
                    if (child.Name.Length > 0 && child.Name is not ("." or ".."))
                    {
                        names.Add(child.Name);
                        if (!children.TryGetValue(parent, out var list))
                            children[parent] = list = [];
                        list.Add(child);
                    }
                }
            }
        }
        return (items, children);
    }

    /// <summary>One file or folder and its names.</summary>
    private (Item Item, List<(uint Parent, Child Name)> Names) ReadItem(uint number, byte[] record)
    {
        var own = Attributes(record);
        var isFolder = (record[0x16] & 2) != 0;
        DateTime? modified = null;
        uint fileAttributes = 0;
        uint? tag = null;
        long? size = null;
        var names = new List<(uint, Child, bool Dos)>();
        foreach (var attribute in Pieces(number, record, own).SelectMany(p => ReferenceEquals(p, record) ? own : Attributes(p)))
        {
            switch (attribute.Type)
            {
                case StandardInformation when !attribute.NonResident:
                    {
                        var value = Value(attribute);
                        if (value.Length < 36)
                            throw Damaged("a file's times are out of bounds");
                        modified = Time(BinaryPrimitives.ReadInt64LittleEndian(value[8..]));
                        fileAttributes = BinaryPrimitives.ReadUInt32LittleEndian(value[32..]);
                        break;
                    }
                case FileName when !attribute.NonResident:
                    {
                        var value = Value(attribute);
                        if (value.Length < 66 || value.Length < 66 + value[64] * 2)
                            throw Damaged("a file's name is out of bounds");
                        var (parent, sequence) = Reference(value);
                        var name = Encoding.Unicode.GetString(value.Slice(66, value[64] * 2)).Replace('/', '_').Replace('\0', '_');
                        // A record past the table (never one of its folders) is as good as any: the file is a lost one.
                        names.Add(((uint)Math.Min(parent, uint.MaxValue), new Child(number, name, sequence), value[65] == 2));
                        break;
                    }
                case ReparsePoint:
                    {
                        var value = Value(attribute, 64 * 1024);
                        if (value.Length < 4)
                            throw Damaged("a reparse point is out of bounds");
                        tag = BinaryPrimitives.ReadUInt32LittleEndian(value);
                        if (tag == SystemCompressed && WofStream.Describe(value).Problem is { } problem)
                            throw new NotSupportedException(problem);
                        break;
                    }
                case DataAttribute when !attribute.Named && !isFolder && (!attribute.NonResident || attribute.FirstCluster == 0):
                    if (attribute.Encrypted)
                        throw ArchiveSafety.Encrypted(_name);
                    size = attribute.NonResident ? attribute.Size : Value(attribute).Length;
                    if (size < 0)
                        throw Damaged("a file's size is out of bounds");
                    break;
            }
        }
        var isLink = tag is { } t && LeftOut(t, isFolder, fileAttributes);
        var hasLong = names.Exists(n => !n.Dos);
        return (new Item(Sequence(record), isFolder, isLink, size ?? 0, modified),
            [.. names.Where(n => !(hasLong && n.Dos)).Select(n => (n.Item1, n.Item2))]);
    }

    /// <summary>
    /// Whether a reparse point stands for something else than a file or folder of this volume, so nothing is unpacked
    /// for it. Throws for files whose content is there but packed in a way Filee doesn't read.
    /// </summary>
    private static bool LeftOut(uint tag, bool isFolder, uint fileAttributes)
    {
        const uint nameSurrogate = 0x20000000, cloud = 0x9000001A, cloudMask = 0xFFFF0FFF;
        const uint appLink = 0x8000001B, socket = 0x80000023, fifo = 0x80000024, charDevice = 0x80000025, blockDevice = 0x80000026;
        const uint offline = 0x1000, recallOnOpen = 0x40000, recallOnRead = 0x400000;
        if ((tag & nameSurrogate) != 0 || tag is appLink or socket or fifo or charDevice or blockDevice)
            return true; // a symbolic link, a junction, a mount point, …
        if (isFolder || tag == SystemCompressed)
            return false; // a cloud folder and the like: its files say themselves what they are
        if ((tag & cloudMask) == cloud)
            return (fileAttributes & (offline | recallOnOpen | recallOnRead)) != 0;
        throw new NotSupportedException(tag switch
        {
            0x80000013 => "NTFS files packed by Windows' deduplication",
            _ => $"NTFS files with a reparse point of type 0x{tag:X8}",
        });
    }

    private static DateTime? Time(long fileTime)
    {
        if (fileTime <= 0 || fileTime > DateTime.MaxValue.ToFileTimeUtc() - TimeSpan.TicksPerDay)
            return null;
        var time = DateTime.FromFileTimeUtc(fileTime).ToLocalTime();
        return time.Year < 1980 ? null : time;
    }

    // ───────── Data ─────────

    /// <summary>Clusters <c>First</c> to <c>First + Count</c> of a file, from <c>Physical</c> on (<see cref="Hole"/>: zeros).</summary>
    private readonly record struct Run(long First, long Physical, long Count);

    /// <summary>Where a file's data lies: in its record, or in runs of clusters.</summary>
    /// <param name="Unit">Clusters of a compression unit; 0: not compressed.</param>
    private sealed record Data(byte[]? Resident, List<Run> Runs, long Size, long Valid, int Unit);

    /// <summary>The unnamed data of a file.</summary>
    private Stream Open(uint number)
    {
        var record = ReadRecord(number);
        var attributes = Pieces(number, record, Attributes(record)).SelectMany(Attributes).ToList();
        var data = Map(attributes.FindAll(a => a.Type == DataAttribute && !a.Named));
        if (attributes.Find(a => a.Type == ReparsePoint) is { Record: not null } reparse && Value(reparse, 64 * 1024) is { Length: >= 4 } value
            && BinaryPrimitives.ReadUInt32LittleEndian(value) == SystemCompressed)
        {
            var packed = Map(attributes.FindAll(a => a.Type == DataAttribute && a.IsNamed(CompressedStream)));
            var size = data.Resident?.Length ?? data.Size;
            if (WofStream.Describe(value).Method is not { } method || packed is { Runs.Count: 0, Resident: null or [] } && size > 0)
                throw Damaged("a compressed file's data is missing");
            return new WofStream(packed.Resident is { } small ? new MemoryStream(small, writable: false) : new FileData(this, packed), method, size, _name);
        }
        return data.Resident is { } bytes ? new MemoryStream(bytes, writable: false) : new FileData(this, data);
    }

    /// <summary>The runs of a file from the attributes that hold them (one, or parts that follow each other).</summary>
    private Data Map(List<Attribute> parts)
    {
        if (parts.Count == 0)
            return new Data([], [], 0, 0, 0);
        if (parts.Exists(p => !p.NonResident))
            return parts.Count == 1 ? new Data(Value(parts[0]).ToArray(), [], 0, 0, 0) : throw Damaged("a file's data is mapped twice");
        parts.Sort((a, b) => a.FirstCluster.CompareTo(b.FirstCluster));
        var runs = new List<Run>();
        long clusters = 0;
        foreach (var part in parts)
            clusters = AddRuns(part, clusters, runs);
        var head = parts[0];
        if (head.Size < 0 || head.Valid < 0 || head.Valid > head.Size)
            throw Damaged("a file's size is out of bounds");
        if (head.Size > clusters * _clusterSize)
            throw Damaged("a file's clusters end before its size");
        var unit = 0;
        if (head.Compression != 0)
        {
            if (head.Compression != 1 || head.UnitShift is 0 or > 16 || (long)_clusterSize << head.UnitShift > MaxUnitSize)
                throw Damaged("a file's compression is invalid");
            unit = 1 << head.UnitShift;
        }
        return new Data(null, runs, head.Size, head.Valid, unit);
    }

    /// <summary>Adds the runs of one attribute, which must start at the file's cluster <paramref name="cluster"/>; returns where they end.</summary>
    private long AddRuns(Attribute attribute, long cluster, List<Run> runs)
    {
        if (attribute.FirstCluster != cluster || attribute.RunsOffset is < 64 || attribute.RunsOffset > attribute.Length)
            throw Damaged("a run list is out of bounds");
        var pairs = attribute.Record.AsSpan(attribute.At + attribute.RunsOffset, attribute.Length - attribute.RunsOffset);
        var most = long.MaxValue / _clusterSize;
        long physical = 0;
        for (var at = 0; ;)
        {
            if (at >= pairs.Length)
                throw Damaged("a run list is out of bounds");
            var sizes = pairs[at++];
            if (sizes == 0)
                break;
            var (countSize, stepSize) = (sizes & 15, sizes >> 4);
            if (countSize is 0 or > 8 || stepSize > 8 || countSize + stepSize > pairs.Length - at)
                throw Damaged("a run list is out of bounds");
            var count = Signed(pairs.Slice(at, countSize));
            at += countSize;
            if (count <= 0 || count > most - cluster)
                throw Damaged("a run is out of bounds");
            if (stepSize == 0)
            {
                runs.Add(new Run(cluster, Hole, count));
            }
            else
            {
                var step = Signed(pairs.Slice(at, stepSize));
                at += stepSize;
                if (step > _clusters || step < -_clusters || (physical += step) < 0 || count > _clusters - physical)
                    throw Damaged("a run lies outside the volume");
                runs.Add(new Run(cluster, physical, count));
            }
            cluster += count;
        }
        if (attribute.LastCluster != cluster - 1)
            throw Damaged("a run list doesn't end where it says");
        return cluster;
    }

    private static long Signed(ReadOnlySpan<byte> bytes)
    {
        long value = (sbyte)bytes[^1];
        for (var i = bytes.Length - 2; i >= 0; i--)
            value = value << 8 | bytes[i];
        return value;
    }

    /// <summary>The run that holds <paramref name="cluster"/>, looked for from the one used last.</summary>
    private Run Find(List<Run> runs, long cluster, ref int last)
    {
        if (last < runs.Count && cluster >= runs[last].First)
        {
            // Mostly the same run or the next one.
            for (var i = last; i < Math.Min(last + 2, runs.Count); i++)
            {
                if (cluster - runs[i].First < runs[i].Count)
                    return runs[last = i];
            }
        }
        var (low, high) = (0, runs.Count - 1);
        while (low <= high)
        {
            var middle = (low + high) / 2;
            if (cluster < runs[middle].First)
                high = middle - 1;
            else if (cluster - runs[middle].First >= runs[middle].Count)
                low = middle + 1;
            else
                return runs[last = middle];
        }
        throw Damaged("a file's clusters end before its size");
    }

    /// <summary>Fills <paramref name="buffer"/> from byte <paramref name="offset"/> of what <paramref name="runs"/> map.</summary>
    private void ReadRuns(List<Run> runs, long offset, Span<byte> buffer)
    {
        var last = 0;
        while (buffer.Length > 0)
        {
            var take = ReadRun(runs, offset, buffer, ref last);
            offset += take;
            buffer = buffer[take..];
        }
    }

    /// <summary>Reads what one run holds of <paramref name="buffer"/>; returns how much.</summary>
    private int ReadRun(List<Run> runs, long offset, Span<byte> buffer, ref int last)
    {
        var run = Find(runs, offset / _clusterSize, ref last);
        var within = offset - run.First * _clusterSize;
        var take = (int)Math.Min(buffer.Length, run.Count * _clusterSize - within);
        if (run.Physical == Hole)
            buffer[..take].Clear();
        else
            ReadCluster(run.Physical, within, buffer[..take]);
        return take;
    }

    private void ReadCluster(long cluster, long within, Span<byte> buffer)
    {
        var at = cluster * _clusterSize + within;
        if (at > _volume.Length - buffer.Length)
            throw Damaged("a cluster lies beyond the end of the image");
        _volume.Position = at;
        _volume.ReadExactly(buffer);
    }

    /// <summary>One compression unit, unpacked into <paramref name="unit"/>.</summary>
    private void ReadUnit(Data data, long number, byte[] packed, byte[] unit, ref int last)
    {
        var first = number * data.Unit;
        var end = data.Runs.Count == 0 ? 0 : data.Runs[^1].First + data.Runs[^1].Count;
        var stored = 0;
        for (var cluster = first; cluster < Math.Min(first + data.Unit, end);)
        {
            var run = Find(data.Runs, cluster, ref last);
            var count = (int)(Math.Min(run.First + run.Count, first + data.Unit) - cluster);
            if (run.Physical != Hole)
            {
                if (stored != cluster - first)
                    throw Damaged("a compressed file's clusters are out of order");
                ReadCluster(run.Physical, (cluster - run.First) * _clusterSize, packed.AsSpan(stored * _clusterSize, count * _clusterSize));
                stored += count;
            }
            cluster += count;
        }
        if (stored == data.Unit)
        {
            packed.CopyTo(unit, 0);
            return;
        }
        try
        {
            Lznt1.Decode(packed.AsSpan(0, stored * _clusterSize), unit);
        }
        catch (InvalidDataException ex)
        {
            throw ArchiveSafety.Damaged(_name, ex.Message, ex);
        }
    }

    /// <summary>A file's data along its runs: holes and what lies past the part written read as zeros.</summary>
    private sealed class FileData(DiskImageNtfs volume, Data data) : Stream
    {
        private readonly byte[] _packed = data.Unit == 0 ? [] : new byte[data.Unit * volume._clusterSize];
        private readonly byte[] _unit = data.Unit == 0 ? [] : new byte[data.Unit * volume._clusterSize];
        private long _unitNumber = -1;
        private int _last;
        private long _position;

        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => data.Size;

        public override long Position
        {
            get => _position;
            set => _position = value >= 0 ? value : throw new ArgumentOutOfRangeException(nameof(value));
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            var left = data.Size - _position;
            if (buffer.Length == 0 || left <= 0)
                return 0;
            buffer = buffer[..(int)Math.Min(Math.Min(buffer.Length, left), 1 << 20)];
            var valid = data.Valid - _position;
            int take;
            if (valid <= 0)
            {
                buffer.Clear();
                take = buffer.Length;
            }
            else if (data.Unit == 0)
            {
                take = volume.ReadRun(data.Runs, _position, buffer[..(int)Math.Min(buffer.Length, valid)], ref _last);
            }
            else
            {
                var number = _position / _unit.Length;
                if (number != _unitNumber)
                {
                    volume.ReadUnit(data, number, _packed, _unit, ref _last);
                    _unitNumber = number;
                }
                var within = (int)(_position - number * _unit.Length);
                take = (int)Math.Min(Math.Min(buffer.Length, valid), _unit.Length - within);
                _unit.AsSpan(within, take).CopyTo(buffer);
            }
            _position += take;
            return take;
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => Position = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => _position + offset,
            _ => data.Size + offset,
        };
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
