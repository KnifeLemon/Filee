// Writes NTFS volumes in code for the disk image tests, from the structures Microsoft publishes (see DiskImageNtfs) and
// independently of that reader: boot sector, file table (in one piece, or in pieces whose runs partly lie in a further
// record), file records with fixups, names with their DOS 8.3 names, resident files, runs forwards and backwards,
// holes, a valid length, LZNT1 units, attribute lists (in the record and in clusters), hard links, streams, links,
// deleted records. The folders' indexes are left empty (neither Filee nor 7-Zip reads them), so Windows wouldn't mount
// one. 7-Zip, where present, reads the same images (NtfsTests).

using System.Buffers.Binary;
using System.Text;
using static Filee.Engines.Tests.ArchiveBuilders;

namespace Filee.Engines.Tests;

/// <summary>How <see cref="NtfsBuilder.Build"/> writes a volume.</summary>
/// <param name="ClusterSize">512 to 2 MB.</param>
/// <param name="RecordSize">1024 or 4096.</param>
/// <param name="Fragment">Files in pieces of one to three clusters, laid out last piece first.</param>
/// <param name="FragmentTable">The file table in pieces; 2: and its later runs in a further record, named by an attribute list.</param>
/// <param name="Sparse">Clusters of zeros are not stored.</param>
/// <param name="Units">Holes only in whole units of 16 clusters, as Windows makes them.</param>
/// <param name="Compress">Files over a kilobyte in LZNT1 units of 16 clusters.</param>
/// <param name="Unwritten">The zeros at a file's end lie past its valid length (the clusters there hold noise).</param>
/// <param name="Lists">Runs per further record: files' data then lies in several records named by an attribute list (0: no lists).</param>
/// <param name="ListInClusters">The attribute lists lie in clusters of their own.</param>
/// <param name="Extras">A symbolic link, a junction, an app link, a socket, a second data stream and a deleted file.</param>
/// <param name="Compressor">Packs a unit in place of the builder's LZNT1, or a piece in place of its XPRESS.</param>
/// <param name="SystemMethod">Files over a kilobyte packed by Windows' system compression (see WofBuilder).</param>
/// <param name="HardLinks">More names of files: path, and the path of the entry it is.</param>
public sealed record NtfsOptions(int ClusterSize = 4096, int RecordSize = 1024, bool Fragment = false, int FragmentTable = 0,
    bool Sparse = false, bool Units = false, bool Compress = false, bool Unwritten = false, int Lists = 0, bool ListInClusters = false, bool Extras = false,
    string Label = "FILEE NTFS", (string Name, string Target)[]? HardLinks = null, Func<byte[], byte[]?>? Compressor = null,
    int? SystemMethod = null);

/// <summary>The records of a volume before their fixups are set, for tests that damage one.</summary>
/// <param name="Records">The file records by number.</param>
/// <param name="Numbers">Path (folders with "/") → record number; "/" is the root.</param>
public sealed record NtfsLayout(Dictionary<int, byte[]> Records, Dictionary<string, int> Numbers)
{
    public byte[] this[string path] => Records[Numbers[path]];

    /// <summary>Where the nth attribute of <paramref name="type"/> starts in a record.</summary>
    public static int Find(byte[] record, uint type, int nth = 0)
    {
        for (int at = BinaryPrimitives.ReadUInt16LittleEndian(record.AsSpan(0x14)); ; at += BinaryPrimitives.ReadInt32LittleEndian(record.AsSpan(at + 4)))
        {
            var t = BinaryPrimitives.ReadUInt32LittleEndian(record.AsSpan(at));
            if (t == uint.MaxValue)
                return -1;
            if (t == type && nth-- == 0)
                return at;
        }
    }
}

internal static class NtfsBuilder
{
    private const int UnitClusters = 16;

    private readonly record struct Run(long Physical, long Count); // Physical -1: a hole

    /// <summary>A volume of <paramref name="entries"/>; <paramref name="patch"/> may change its records before they are written.</summary>
    public static byte[] Build(IReadOnlyList<TestEntry> entries, NtfsOptions? options = null, Action<NtfsLayout>? patch = null)
    {
        var o = options ?? new NtfsOptions();
        var cs = o.ClusterSize;
        var image = new MemoryStream();
        long next = (8192 + cs - 1) / cs; // $Boot
        void Store(long cluster, ReadOnlySpan<byte> data)
        {
            image.Position = cluster * cs;
            image.Write(data);
            if (image.Length < (cluster + (data.Length + cs - 1) / cs) * cs)
                image.SetLength((cluster + (data.Length + cs - 1) / cs) * cs);
        }

        // Clusters for the data: in a row, or in pieces with the last one first.
        List<Run> Allocate(ReadOnlySpan<byte> data, bool fragment)
        {
            var count = (data.Length + cs - 1) / cs;
            if (count == 0)
                return [];
            var sizes = new List<int>();
            for (var left = count; left > 0; left -= sizes[^1])
                sizes.Add(fragment ? Math.Min(left, 1 + sizes.Count % 3) : left);
            var runs = new Run[sizes.Count];
            for (var i = sizes.Count - 1; i >= 0; i--)
            {
                runs[i] = new Run(next, sizes[i]);
                next += sizes[i] + (fragment ? 1 : 0);
            }
            var at = 0;
            for (var i = 0; i < runs.Length; i++)
            {
                var length = Math.Min(sizes[i] * cs, data.Length - at);
                Store(runs[i].Physical, data.Slice(at, length));
                at += length;
            }
            return [.. runs];
        }

        var layout = new NtfsLayout([], []);
        var user = 24;
        int NewRecord() => user++;
        ushort SequenceOf(int number) => (ushort)(number < 16 ? Math.Max(1, number) : 1 + number % 7);
        ulong Reference(int number) => (uint)number | (ulong)SequenceOf(number) << 48;

        // ───── The data attribute(s) of a file ─────
        // Returns the attributes to place: one, or parts of o.Lists runs each.
        List<(long First, byte[] Bytes)> Data(byte[] data)
        {
            if (data.Length <= 600)
                return [(0, Resident(0x80, data))];
            var valid = data.Length;
            while (o.Unwritten && valid > 0 && data[valid - 1] == 0)
                valid--;
            var stored = data;
            if (valid < data.Length)
                stored = [.. data.AsSpan(0, valid), .. Noise(data.Length - valid, 77)];
            var runs = new List<Run>();
            if (o.Compress)
            {
                var unit = UnitClusters * cs;
                for (var at = 0; at < data.Length; at += unit)
                {
                    var plain = new byte[unit];
                    data.AsSpan(at, Math.Min(unit, data.Length - at)).CopyTo(plain);
                    if (plain.AsSpan().IndexOfAnyExcept((byte)0) < 0)
                    {
                        runs.Add(new Run(-1, UnitClusters));
                        continue;
                    }
                    var packed = (o.Compressor ?? Lznt1)(plain);
                    var clusters = packed is null ? UnitClusters : (packed.Length + 2 + cs - 1) / cs;
                    if (clusters >= UnitClusters)
                    {
                        runs.AddRange(Allocate(plain, o.Fragment));
                        continue;
                    }
                    runs.AddRange(Allocate([.. packed!, .. new byte[clusters * cs - packed!.Length]], o.Fragment));
                    runs.Add(new Run(-1, UnitClusters - clusters));
                }
            }
            else if (o.Sparse)
            {
                var step = o.Units ? UnitClusters : 1;
                stored = [.. stored, .. new byte[(step * cs - stored.Length % (step * cs)) % (step * cs)]];
                for (var at = 0; at < stored.Length; at += step * cs)
                {
                    var clusters = stored.AsSpan(at, Math.Min(step * cs, stored.Length - at));
                    if (clusters.IndexOfAnyExcept((byte)0) >= 0)
                        runs.AddRange(Allocate(clusters, false));
                    else if (runs.Count > 0 && runs[^1].Physical < 0)
                        runs[^1] = runs[^1] with { Count = runs[^1].Count + step };
                    else
                        runs.Add(new Run(-1, step));
                }
            }
            else
            {
                runs = Allocate(stored, o.Fragment);
            }
            var flags = (ushort)(o.Compress ? 0x0001 : o.Sparse ? 0x8000 : 0);
            var parts = new List<(long, byte[])>();
            long first = 0;
            foreach (var part in o.Lists > 0 ? runs.Chunk(o.Lists) : [[.. runs]])
            {
                parts.Add((first, NonResident(0x80, part, first, data.Length, valid, flags, cs, o.Units)));
                first += part.Sum(r => r.Count);
            }
            return parts;
        }

        // ───── Records ─────
        void Record(int number, bool folder, List<(uint Type, byte[] Bytes)> attributes, ulong baseRecord = 0, bool deleted = false)
        {
            var record = new byte[o.RecordSize];
            "FILE"u8.CopyTo(record);
            var fixups = o.RecordSize / 512 + 1;
            BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(4), 0x30);
            BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(6), (ushort)fixups);
            BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(0x10), SequenceOf(number));
            BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(0x12), (ushort)attributes.Count(a => a.Type == 0x30));
            var at = (0x30 + fixups * 2 + 7) & ~7;
            BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(0x14), (ushort)at);
            BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(0x16), (ushort)((deleted ? 0 : 1) | (folder ? 2 : 0)));
            BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(0x1C), (uint)o.RecordSize);
            BinaryPrimitives.WriteUInt64LittleEndian(record.AsSpan(0x20), baseRecord);
            BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(0x2C), (uint)number);
            ushort instance = 0;
            foreach (var (_, bytes) in attributes.OrderBy(a => a.Type))
            {
                bytes.CopyTo(record, at);
                BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(at + 14), instance++);
                at += bytes.Length;
            }
            BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(0x28), instance);
            BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(at), uint.MaxValue);
            BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(0x18), (uint)at + 8);
            layout.Records.Add(number, record);
        }

        byte[] ListAttribute(List<(uint Type, long First, int Record)> items, int number)
        {
            var list = new MemoryStream();
            foreach (var (type, first, record) in items.OrderBy(i => i.Type).ThenBy(i => i.First))
            {
                var entry = new byte[32];
                BinaryPrimitives.WriteUInt32LittleEndian(entry, type);
                BinaryPrimitives.WriteUInt16LittleEndian(entry.AsSpan(4), 32);
                entry[7] = 26;
                BinaryPrimitives.WriteInt64LittleEndian(entry.AsSpan(8), first);
                BinaryPrimitives.WriteUInt64LittleEndian(entry.AsSpan(16), Reference(record < 0 ? number : record));
                list.Write(entry);
            }
            var bytes = list.ToArray();
            return o.ListInClusters ? NonResident(0x20, [.. Allocate(bytes, false)], 0, bytes.Length, bytes.Length, 0, cs) : Resident(0x20, bytes);
        }

        // ───── The tree ─────
        var numbers = layout.Numbers;
        numbers["/"] = 5;
        int Folder(string path)
        {
            if (path.Length == 0)
                return 5;
            if (numbers.TryGetValue(path + "/", out var known))
                return known;
            var parent = Folder(path.Contains('/') ? path[..path.LastIndexOf('/')] : "");
            var number = numbers[path + "/"] = NewRecord();
            var time = entries.FirstOrDefault(e => e.IsFolder && e.Name.TrimEnd('/') == path)?.Time ?? KnownTime;
            Record(number, true, [(0x10, Times(time, 0)), .. Names(path, parent, time, 0x10000000), (0x90, EmptyIndex(cs))]);
            return number;
        }
        IEnumerable<(uint, byte[])> Names(string path, int parent, DateTime time, uint flags)
        {
            var leaf = path[(path.LastIndexOf('/') + 1)..];
            var dos = leaf.Length <= 12 && leaf.All(c => char.IsAsciiLetterUpper(c) || char.IsAsciiDigit(c) || c == '.') && leaf.IndexOf('.') is var dot
                      && (dot < 0 ? leaf.Length <= 8 : dot is > 0 and <= 8 && leaf.Length - dot <= 4 && leaf.LastIndexOf('.') == dot);
            yield return (0x30, Resident(0x30, Name(leaf, Reference(parent), time, dos ? (byte)3 : (byte)1, flags)));
            if (!dos)
                yield return (0x30, Resident(0x30, Name($"N{user:X6}~1", Reference(parent), time, 2, flags)));
        }

        foreach (var entry in entries)
        {
            var path = entry.Name.TrimEnd('/');
            if (entry.IsFolder)
            {
                Folder(path);
                continue;
            }
            var parent = Folder(path.Contains('/') ? path[..path.LastIndexOf('/')] : "");
            var number = numbers[path] = NewRecord();
            var names = Names(path, parent, entry.Time, 0x20).ToList();
            foreach (var link in (o.HardLinks ?? []).Where(l => l.Target == path))
                names.AddRange(Names(link.Name, Folder(link.Name.Contains('/') ? link.Name[..link.Name.LastIndexOf('/')] : ""), entry.Time, 0x20));
            var system = o.SystemMethod is not null && entry.Data!.Length > 1024;
            var data = system ? [] : Data(entry.Data!);
            List<(uint, byte[])> own = [(0x10, Times(entry.Time, o.Compress ? 0x820u : system ? 0x620u : 0x20u))];
            if (system)
            {
                var length = entry.Data!.Length;
                var hole = (length + UnitClusters * cs - 1) / (UnitClusters * cs) * UnitClusters;
                var packed = WofBuilder.Pack(entry.Data, o.SystemMethod!.Value, o.Compressor);
                data = [(0, NonResident(0x80, [new Run(-1, hole)], 0, length, length, 0x8000, cs, units: true))];
                own.Add((0xC0, Resident(0xC0, WofBuilder.Reparse(o.SystemMethod.Value))));
                names.Add((0x80, Named(NonResident(0x80, [.. Allocate(packed, o.Fragment)], 0, packed.Length, packed.Length, 0, cs), "WofCompressedData")));
            }
            if (o.Extras && names.Count == 2)
                own.Add((0x80, Resident(0x80, "[ZoneTransfer]\r\nZoneId=3\r\n"u8.ToArray(), "Zone.Identifier")));
            if (o.Lists == 0 || data.Count == 1 && names.Count <= 2)
            {
                Record(number, false, [.. own, .. data.Select(d => (0x80u, d.Bytes)), .. names]);
                continue;
            }
            // The first name and data part stay, each further part gets a record, and so do the other names together.
            var list = new List<(uint, long, int)> { (0x10, 0, -1), (0x30, 0, -1), (0x80, 0, -1) };
            foreach (var (first, bytes) in data.Skip(1))
            {
                var piece = NewRecord();
                Record(piece, false, [(0x80, bytes)], Reference(number));
                list.Add((0x80, first, piece));
            }
            if (names.Count > 1)
            {
                var piece = NewRecord();
                Record(piece, false, [.. names.Skip(1)], Reference(number));
                list.Add((0x30, 0, piece));
            }
            Record(number, false, [.. own, names[0], (0x80, data[0].Bytes), (0x20, ListAttribute(list, number))]);
        }

        if (o.Extras)
        {
            void Extra(string name, bool folder, uint tag, uint flags, params (uint, byte[])[] more)
            {
                var reparse = new byte[8 + 32];
                BinaryPrimitives.WriteUInt32LittleEndian(reparse, tag);
                BinaryPrimitives.WriteUInt16LittleEndian(reparse.AsSpan(4), 32);
                var number = numbers[folder ? name + "/" : name] = NewRecord();
                Record(number, folder, [(0x10, Times(KnownTime, flags | 0x400)), .. Names(name, 5, KnownTime, flags | 0x400), (0xC0, Resident(0xC0, reparse)), .. more]);
            }
            Extra("link", false, 0xA000000C, 0x20, (0x80, Resident(0x80, [])));
            Extra("junction", true, 0xA0000003, 0x10, (0x90, EmptyIndex(cs)));
            Extra("app.exe", false, 0x8000001B, 0x20, (0x80, Resident(0x80, [])));
            Extra("socket", false, 0x80000023, 0x20, (0x80, Resident(0x80, [])));
            Extra("online only.bin", false, 0x9000601A, 0x401020, (0x80, NonResident(0x80, [new Run(-1, 4)], 0, 4L * cs, 4L * cs, 0x8000, cs)));
            var deleted = NewRecord();
            Record(deleted, false, [(0x10, Times(KnownTime, 0x20)), .. Names("deleted.txt", 5, KnownTime, 0x20), (0x80, Resident(0x80, "gone"u8.ToArray()))], deleted: true);
        }

        // ───── The file system's own files ─────
        void System(int number, string name, params (uint, byte[])[] more) =>
            Record(number, number is 5 or 11, [(0x10, Times(KnownTime, 6)), (0x30, Resident(0x30, Name(name, Reference(5), KnownTime, 3, number is 5 or 11 ? 0x10000006u : 6u))), .. more]);
        System(2, "$LogFile", (0x80, Resident(0x80, [])));
        System(3, "$Volume", (0x60, Resident(0x60, Encoding.Unicode.GetBytes(o.Label))), (0x70, Resident(0x70, [0, 0, 0, 0, 0, 0, 0, 0, 3, 1, 0, 0])), (0x80, Resident(0x80, [])));
        System(4, "$AttrDef", (0x80, Resident(0x80, [])));
        System(5, ".", (0x90, EmptyIndex(cs)));
        System(8, "$BadClus", (0x80, Resident(0x80, [])));
        System(9, "$Secure", (0x80, Resident(0x80, [])));
        System(10, "$UpCase", (0x80, Resident(0x80, [])));
        System(11, "$Extend", (0x90, EmptyIndex(cs)));
        var quota = NewRecord();
        Record(quota, false, [(0x10, Times(KnownTime, 6)), (0x30, Resident(0x30, Name("$Quota", Reference(11), KnownTime, 3, 6))), (0x80, Resident(0x80, "not a user's file"u8.ToArray()))]);

        // The table itself: its clusters are taken now, its records written at the end.
        var tableBytes = (int)(((long)user * o.RecordSize + cs - 1) / cs * cs);
        var table = Allocate(new byte[tableBytes], o.FragmentTable > 0);
        if (table[0].Count * cs < 16 * o.RecordSize && o.FragmentTable > 0)
        {
            // Its first piece must hold the records every reader starts with.
            var head = (int)((16L * o.RecordSize + cs - 1) / cs);
            table = [.. Allocate(new byte[Math.Min(tableBytes, head * cs)], false), .. Allocate(new byte[Math.Max(0, tableBytes - head * cs)], true)];
        }
        var used = new byte[(user + 63) / 64 * 8];
        foreach (var number in layout.Records.Keys.Concat([0, 1, 6, 7, 12, 13, 14, 15]))
        {
            if (!layout.Records.TryGetValue(number, out var r) || (r[0x16] & 1) != 0)
                used[number / 8] |= (byte)(1 << number % 8);
        }
        var bitmap = Allocate(used, false);
        (uint, byte[]) TableRuns(IEnumerable<Run> runs, long first) => (0x80, NonResident(0x80, [.. runs], first, tableBytes, tableBytes, 0, cs));
        var tableBitmap = (0xB0u, NonResident(0xB0, [.. bitmap], 0, used.Length, used.Length, 0, cs));
        if (o.FragmentTable > 1 && table.Count > 1)
        {
            Record(15, false, [TableRuns(table.Skip(1), table[0].Count)], Reference(0));
            var list = ListAttribute([(0x10, 0, -1), (0x30, 0, -1), (0x80, 0, -1), (0x80, table[0].Count, 15), (0xB0, 0, -1)], 0);
            System(0, "$MFT", (0x20, list), TableRuns(table.Take(1), 0), tableBitmap);
        }
        else
        {
            System(0, "$MFT", TableRuns(table, 0), tableBitmap);
        }
        var mirror = Allocate(new byte[4 * o.RecordSize], false);
        System(1, "$MFTMirr", (0x80, NonResident(0x80, [.. mirror], 0, 4 * o.RecordSize, 4 * o.RecordSize, 0, cs)));
        System(7, "$Boot", (0x80, NonResident(0x80, [new Run(0, (8192 + cs - 1) / cs)], 0, 8192, 8192, 0, cs)));
        var clusters = next + (next + 7) / 8 / cs + 1;
        var free = Allocate([.. Enumerable.Repeat((byte)0xFF, (int)((clusters + 7) / 8))], false);
        System(6, "$Bitmap", (0x80, NonResident(0x80, [.. free], 0, (clusters + 7) / 8, (clusters + 7) / 8, 0, cs)));

        patch?.Invoke(layout);

        var records = new byte[tableBytes];
        foreach (var (number, record) in layout.Records)
        {
            var at = records.AsSpan(number * o.RecordSize, o.RecordSize);
            record.CopyTo(at);
            BinaryPrimitives.WriteUInt16LittleEndian(at[0x30..], (ushort)(0x1234 + number));
            for (var s = 1; s <= o.RecordSize / 512; s++)
            {
                at.Slice(s * 512 - 2, 2).CopyTo(at[(0x30 + s * 2)..]);
                at.Slice(0x30, 2).CopyTo(at[(s * 512 - 2)..]);
            }
        }
        var written = 0;
        foreach (var run in table)
        {
            Store(run.Physical, records.AsSpan(written, (int)Math.Min(run.Count * cs, records.Length - written)));
            written += (int)run.Count * cs;
        }
        Store(mirror[0].Physical, records.AsSpan(0, 4 * o.RecordSize));

        // The boot sector, and its copy in the sector behind the volume.
        var boot = new byte[512];
        ((ReadOnlySpan<byte>)[0xEB, 0x52, 0x90]).CopyTo(boot);
        "NTFS    "u8.CopyTo(boot.AsSpan(3));
        BinaryPrimitives.WriteUInt16LittleEndian(boot.AsSpan(11), 512);
        var perCluster = cs / 512;
        boot[13] = (byte)(perCluster <= 128 ? perCluster : 256 - int.Log2(perCluster));
        boot[21] = 0xF8;
        BinaryPrimitives.WriteUInt16LittleEndian(boot.AsSpan(24), 63);
        BinaryPrimitives.WriteUInt16LittleEndian(boot.AsSpan(26), 255);
        BinaryPrimitives.WriteUInt32LittleEndian(boot.AsSpan(36), 0x00800080);
        BinaryPrimitives.WriteInt64LittleEndian(boot.AsSpan(0x28), clusters * perCluster);
        BinaryPrimitives.WriteInt64LittleEndian(boot.AsSpan(0x30), table[0].Physical);
        BinaryPrimitives.WriteInt64LittleEndian(boot.AsSpan(0x38), mirror[0].Physical);
        boot[0x40] = o.RecordSize >= cs ? (byte)(o.RecordSize / cs) : (byte)-int.Log2(o.RecordSize);
        boot[0x44] = cs <= 4096 ? (byte)(4096 / cs) : unchecked((byte)-12);
        BinaryPrimitives.WriteUInt64LittleEndian(boot.AsSpan(0x48), 0x1122334455667788);
        BinaryPrimitives.WriteUInt16LittleEndian(boot.AsSpan(510), 0xAA55);
        image.Position = 0;
        image.Write(boot);
        image.SetLength(clusters * cs + 512);
        image.Position = clusters * cs;
        image.Write(boot);
        return image.ToArray();
    }

    // ───────────────────────── Attributes ─────────────────────────

    private static byte[] Resident(uint type, byte[] value, string name = "")
    {
        var at = (24 + name.Length * 2 + 7) & ~7;
        var bytes = new byte[(at + value.Length + 7) & ~7];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, type);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4), bytes.Length);
        bytes[9] = (byte)name.Length;
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(10), 24);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(16), value.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(20), (ushort)at);
        bytes[22] = (byte)(type == 0x30 ? 1 : 0);
        Encoding.Unicode.GetBytes(name).CopyTo(bytes, 24);
        value.CopyTo(bytes, at);
        return bytes;
    }

    private static byte[] NonResident(uint type, Run[] runs, long first, long size, long valid, ushort flags, int clusterSize, bool units = false)
    {
        units |= (flags & 0xFF) != 0;
        var pairs = new MemoryStream();
        long previous = 0;
        foreach (var run in runs)
        {
            var count = Shortest(run.Count);
            var step = run.Physical < 0 ? [] : Shortest(run.Physical - previous);
            pairs.WriteByte((byte)(step.Length << 4 | count.Length));
            pairs.Write(count);
            pairs.Write(step);
            if (run.Physical >= 0)
                previous = run.Physical;
        }
        pairs.WriteByte(0);
        var at = flags != 0 ? 72 : 64;
        var bytes = new byte[(at + (int)pairs.Length + 7) & ~7];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, type);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4), bytes.Length);
        bytes[8] = 1;
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(10), (ushort)at);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(12), flags);
        var clusters = runs.Sum(r => r.Count);
        BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(16), first);
        BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(24), first + clusters - 1);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(32), (ushort)at);
        bytes[34] = (byte)(units && flags != 0 && first == 0 ? 4 : 0);
        if (first == 0)
        {
            var unit = (long)clusterSize * (units && flags != 0 ? UnitClusters : 1);
            BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(40), (size + unit - 1) / unit * unit);
            BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(48), size);
            BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(56), valid);
            if (flags != 0)
                BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(64), runs.Where(r => r.Physical >= 0).Sum(r => r.Count) * clusterSize);
        }
        pairs.ToArray().CopyTo(bytes, at);
        return bytes;

        static byte[] Shortest(long value)
        {
            var bytes = new byte[8];
            BinaryPrimitives.WriteInt64LittleEndian(bytes, value);
            var length = 8;
            while (length > 1 && bytes[length - 1] == (byte)((sbyte)bytes[length - 2] < 0 ? 0xFF : 0))
                length--;
            return bytes[..length];
        }
    }

    /// <summary>A non-resident attribute with a name put in front of its runs.</summary>
    private static byte[] Named(byte[] attribute, string name)
    {
        int at = BinaryPrimitives.ReadUInt16LittleEndian(attribute.AsSpan(32));
        var room = (name.Length * 2 + 7) & ~7;
        byte[] bytes = [.. attribute.AsSpan(0, at), .. Encoding.Unicode.GetBytes(name), .. new byte[room - name.Length * 2], .. attribute.AsSpan(at)];
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4), bytes.Length);
        bytes[9] = (byte)name.Length;
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(32), (ushort)(at + room));
        return bytes;
    }

    /// <summary>$STANDARD_INFORMATION: the changed time is the entry's, the others differ from it.</summary>
    private static byte[] Times(DateTime time, uint flags)
    {
        var value = new byte[72];
        var stamp = time.ToFileTimeUtc();
        BinaryPrimitives.WriteInt64LittleEndian(value, stamp - TimeSpan.TicksPerDay);
        BinaryPrimitives.WriteInt64LittleEndian(value.AsSpan(8), stamp);
        BinaryPrimitives.WriteInt64LittleEndian(value.AsSpan(16), stamp + TimeSpan.TicksPerDay);
        BinaryPrimitives.WriteInt64LittleEndian(value.AsSpan(24), stamp + TimeSpan.TicksPerDay);
        BinaryPrimitives.WriteUInt32LittleEndian(value.AsSpan(32), flags);
        return Resident(0x10, value);
    }

    private static byte[] Name(string name, ulong parent, DateTime time, byte kind, uint flags)
    {
        var value = new byte[66 + name.Length * 2];
        BinaryPrimitives.WriteUInt64LittleEndian(value, parent);
        foreach (var at in (ReadOnlySpan<int>)[8, 16, 24, 32])
            BinaryPrimitives.WriteInt64LittleEndian(value.AsSpan(at), time.ToFileTimeUtc());
        BinaryPrimitives.WriteUInt32LittleEndian(value.AsSpan(56), flags);
        value[64] = (byte)name.Length;
        value[65] = kind;
        Encoding.Unicode.GetBytes(name).CopyTo(value, 66);
        return value;
    }

    /// <summary>$INDEX_ROOT "$I30" without entries but the end.</summary>
    private static byte[] EmptyIndex(int clusterSize)
    {
        var value = new byte[48];
        BinaryPrimitives.WriteUInt32LittleEndian(value, 0x30);
        BinaryPrimitives.WriteUInt32LittleEndian(value.AsSpan(4), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(value.AsSpan(8), 4096);
        value[12] = (byte)Math.Max(1, 4096 / clusterSize);
        BinaryPrimitives.WriteUInt32LittleEndian(value.AsSpan(16), 16);
        BinaryPrimitives.WriteUInt32LittleEndian(value.AsSpan(20), 32);
        BinaryPrimitives.WriteUInt32LittleEndian(value.AsSpan(24), 32);
        BinaryPrimitives.WriteUInt16LittleEndian(value.AsSpan(40), 16);
        BinaryPrimitives.WriteUInt32LittleEndian(value.AsSpan(44), 2);
        return Resident(0x90, value, "$I30");
    }

    // ───────────────────────── LZNT1 ─────────────────────────

    /// <summary>LZNT1 data ([MS-XCA] 2.5) of <paramref name="data"/>, chunks that don't shrink stored as they are.</summary>
    public static byte[] Lznt1(byte[] data)
    {
        var output = new MemoryStream();
        for (var start = 0; start < data.Length; start += 4096)
        {
            var chunk = data.AsSpan(start, Math.Min(4096, data.Length - start));
            var packed = Lznt1Chunk(chunk);
            var stored = packed.Length >= chunk.Length;
            var length = stored ? chunk.Length : packed.Length;
            var header = new byte[2];
            BinaryPrimitives.WriteUInt16LittleEndian(header, (ushort)((stored ? 0x3000 : 0xB000) | length - 1));
            output.Write(header);
            output.Write(stored ? chunk : packed);
        }
        return output.ToArray();
    }

    private static byte[] Lznt1Chunk(ReadOnlySpan<byte> chunk)
    {
        var output = new List<byte>();
        var last = new Dictionary<int, int>();
        var (flagAt, item) = (0, 8);
        for (var at = 0; at < chunk.Length;)
        {
            if (item == 8)
            {
                (flagAt, item) = (output.Count, 0);
                output.Add(0);
            }
            var key = at + 3 <= chunk.Length ? chunk[at] | chunk[at + 1] << 8 | chunk[at + 2] << 16 : -1;
            var distanceBits = 4;
            while (at > 1 << distanceBits)
                distanceBits++;
            var from = key >= 0 && last.TryGetValue(key, out var seen) ? seen : -1;
            var length = 0;
            if (from >= 0)
            {
                var most = Math.Min(chunk.Length - at, (1 << 16 - distanceBits) + 2);
                while (length < most && chunk[from + length] == chunk[at + length])
                    length++;
            }
            if (key >= 0)
                last[key] = at;
            if (length >= 3)
            {
                output[flagAt] |= (byte)(1 << item);
                var match = at - from - 1 << 16 - distanceBits | length - 3;
                output.Add((byte)match);
                output.Add((byte)(match >> 8));
                at += length;
            }
            else
            {
                output.Add(chunk[at++]);
            }
            item++;
        }
        return [.. output];
    }
}
