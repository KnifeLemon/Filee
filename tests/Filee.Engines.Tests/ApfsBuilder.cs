// Writes APFS containers in code for the disk image tests, from Apple's "Apple File System Reference" and independently of
// DiskImageApfs: container superblock with an older checkpoint behind it, object maps (also with entries of
// older transactions), volumes with a file tree of several levels, hashed and plain names, files in pieces and with holes,
// hard links, symbolic links, a private folder, and files compressed the way macOS keeps them (DecmpfsBuilder). The
// space manager and the other structures only a writer needs are left out. 7-Zip, where present, reads the same images
// (ApfsTests).

using System.Buffers.Binary;
using System.Text;
using static Filee.Engines.Tests.ArchiveBuilders;

namespace Filee.Engines.Tests;

/// <summary>How <see cref="ApfsBuilder"/> writes a container.</summary>
/// <param name="CaseSensitive">Names compared as they are; they are hashed all the same.</param>
/// <param name="PlainNames">Folder entries without a hash of their name (neither kind of comparison ignores anything).</param>
/// <param name="Fragment">Files in pieces of one to three blocks, the last piece first.</param>
/// <param name="Sparse">Blocks of zeros are holes.</param>
/// <param name="Cloned">Files' data has a number of its own, as after cloning a file.</param>
/// <param name="Links">A symbolic link, a device, a file that is only in iCloud, and the system's private folder and file.</param>
/// <param name="HardLinks">More names of files: path, and the path of the entry it is.</param>
/// <param name="Older">Block 0 is of an older transaction, and the object maps also have entries of one.</param>
/// <param name="Encrypted">The volumes say they are encrypted (their data isn't).</param>
public sealed record ApfsOptions(int BlockSize = 4096, bool CaseSensitive = false, bool PlainNames = false, bool Fragment = false,
    bool Sparse = false, bool Cloned = false, bool Links = false, MacCompression Compression = MacCompression.None, bool Encrypted = false, bool Older = false,
    (string Name, string Target)[]? HardLinks = null);

/// <summary>Where things lie in an image, for tests that damage one.</summary>
/// <param name="Blocks">Byte offsets by name: "superblock", "map", "volume", "volume map", "files" (the file tree's root).</param>
/// <param name="Records">Path → offset of the value of its inode.</param>
public sealed record ApfsLayout(int BlockSize, Dictionary<string, int> Blocks, Dictionary<string, int> Records)
{
    /// <summary>Changes the object in the block that holds <paramref name="at"/> and makes its checksum right again.</summary>
    public void Change(byte[] image, int at, Action<byte[]> change)
    {
        change(image);
        ApfsBuilder.Seal(image.AsSpan(at / BlockSize * BlockSize, BlockSize));
    }
}

internal static class ApfsBuilder
{
    private const ulong Now = 77;
    private const uint Virtual = 0, Physical = 0x40000000, Ephemeral = 0x80000000;

    public static byte[] Build(IReadOnlyList<TestEntry> entries, ApfsOptions? options = null, Action<byte[], ApfsLayout>? patch = null) =>
        Build([("Filee APFS", entries)], options, patch);

    public static byte[] Build((string Label, IReadOnlyList<TestEntry> Entries)[] volumes, ApfsOptions? options = null, Action<byte[], ApfsLayout>? patch = null)
    {
        var o = options ?? new ApfsOptions();
        var image = new Image(o.BlockSize);
        var layout = new ApfsLayout(o.BlockSize, [], []);
        const int descriptors = 8, checkpointData = 8;
        image.Next = 1 + descriptors + checkpointData;

        const ulong spaceManager = 1024;
        var numbers = spaceManager + 1;
        var map = new List<(ulong Number, long Address)>();
        foreach (var (label, entries) in volumes)
        {
            var number = numbers++;
            map.Add((number, Volume(image, o, label, entries, (uint)map.Count, number, ref numbers, layout)));
        }
        var mapAddress = ObjectMap(image, map, o.Older);
        layout.Blocks["map"] = (int)mapAddress * o.BlockSize;

        // The checkpoints: an older one that knows no volume, then the current one, which block 0 is a copy of (or of the
        // older one, when the disk wasn't unmounted).
        byte[] Super(ulong transaction)
        {
            var super = new byte[o.BlockSize];
            Header(super, 1, transaction, Ephemeral | 1);
            "NXSB"u8.CopyTo(super.AsSpan(32));
            BinaryPrimitives.WriteInt32LittleEndian(super.AsSpan(36), o.BlockSize);
            BinaryPrimitives.WriteInt64LittleEndian(super.AsSpan(40), image.Next);
            super[64] = 2; // version 2
            super.AsSpan(72, 16).Fill(0x5A);
            BinaryPrimitives.WriteUInt64LittleEndian(super.AsSpan(88), numbers);
            BinaryPrimitives.WriteUInt64LittleEndian(super.AsSpan(96), transaction + 1);
            BinaryPrimitives.WriteInt32LittleEndian(super.AsSpan(104), descriptors);
            BinaryPrimitives.WriteInt32LittleEndian(super.AsSpan(108), checkpointData);
            BinaryPrimitives.WriteInt64LittleEndian(super.AsSpan(112), 1);
            BinaryPrimitives.WriteInt64LittleEndian(super.AsSpan(120), 1 + descriptors);
            BinaryPrimitives.WriteInt32LittleEndian(super.AsSpan(128), 4);
            BinaryPrimitives.WriteInt32LittleEndian(super.AsSpan(132), 1);
            BinaryPrimitives.WriteInt32LittleEndian(super.AsSpan(136), 2);
            BinaryPrimitives.WriteInt32LittleEndian(super.AsSpan(140), 2);
            BinaryPrimitives.WriteInt32LittleEndian(super.AsSpan(148), 1);
            BinaryPrimitives.WriteUInt64LittleEndian(super.AsSpan(152), spaceManager);
            BinaryPrimitives.WriteInt64LittleEndian(super.AsSpan(160), mapAddress);
            BinaryPrimitives.WriteInt32LittleEndian(super.AsSpan(180), Math.Max(1, map.Count));
            for (var i = 0; i < map.Count && transaction == Now; i++)
                BinaryPrimitives.WriteUInt64LittleEndian(super.AsSpan(184 + i * 8), map[i].Number);
            return Seal(super);
        }
        byte[] Checkpoint(ulong transaction, int address)
        {
            var block = new byte[o.BlockSize];
            Header(block, (ulong)address, transaction, Physical | 12);
            block[32] = 1; // the last one
            block[36] = 1;
            BinaryPrimitives.WriteUInt32LittleEndian(block.AsSpan(40), Ephemeral | 5);
            BinaryPrimitives.WriteInt32LittleEndian(block.AsSpan(48), o.BlockSize);
            BinaryPrimitives.WriteUInt64LittleEndian(block.AsSpan(64), spaceManager);
            BinaryPrimitives.WriteInt64LittleEndian(block.AsSpan(72), 1 + descriptors);
            return Seal(block);
        }
        // The space manager's sizes only: its lists of free blocks are left out.
        var space = new byte[o.BlockSize];
        Header(space, spaceManager, Now, Ephemeral | 5);
        foreach (var (i, value) in new[] { o.BlockSize, o.BlockSize * 8, (o.BlockSize - 40) / 32, (o.BlockSize - 40) / 8, (int)image.Next, 0, 1, 0, 1 }.Index())
            BinaryPrimitives.WriteInt32LittleEndian(space.AsSpan(32 + i * 4), value);
        image.Write(1 + descriptors, Seal(space));
        image.Write(0, Super(o.Older ? Now - 1 : Now));
        image.Write(1, Checkpoint(Now - 1, 1));
        image.Write(2, Super(Now - 1));
        image.Write(3, Checkpoint(Now, 3));
        image.Write(4, Super(Now));
        // The next one was being written when the disk was pulled.
        var torn = Super(Now + 1);
        torn[100] ^= 0xFF;
        image.Write(6, torn);
        layout.Blocks["superblock"] = 4 * o.BlockSize;
        var bytes = image.ToArray();
        patch?.Invoke(bytes, layout);
        return bytes;
    }

    private static long Volume(Image image, ApfsOptions o, string label, IReadOnlyList<TestEntry> entries, uint index, ulong number, ref ulong numbers, ApfsLayout layout)
    {
        var bs = o.BlockSize;
        var records = new List<(byte[] Key, byte[] Value, string? Path)>();
        var inodes = 16ul;

        // The extents of a stream, and its size as the inode or attribute tells it.
        long holes = 0;
        byte[] Stream(ulong owner, byte[] data, bool hasRecord = true)
        {
            var count = (data.Length + bs - 1) / bs;
            var pieces = new List<(int First, int Count, bool Hole)>();
            for (var i = 0; i < count;)
            {
                bool Empty(int block) => o.Sparse && data.AsSpan(block * bs, Math.Min(bs, data.Length - block * bs)).IndexOfAnyExcept((byte)0) < 0;
                var hole = Empty(i);
                var length = 1;
                while (i + length < count && Empty(i + length) == hole && (hole || !o.Fragment || length <= pieces.Count % 3))
                    length++;
                pieces.Add((i, length, hole));
                i += length;
            }
            foreach (var (first, length, hole) in o.Fragment ? Enumerable.Reverse(pieces) : pieces)
            {
                long address = 0;
                if (!hole)
                {
                    address = image.Next;
                    image.Next += length + (o.Fragment ? 1 : 0);
                    image.Write(address, data.AsSpan(first * bs, Math.Min(length * bs, data.Length - first * bs)));
                }
                var key = Key(owner, 8, 8);
                BinaryPrimitives.WriteInt64LittleEndian(key.AsSpan(8), (long)first * bs);
                var value = new byte[24];
                BinaryPrimitives.WriteInt64LittleEndian(value, (long)length * bs);
                BinaryPrimitives.WriteInt64LittleEndian(value.AsSpan(8), address);
                records.Add((key, value, null));
            }
            var stream = new byte[40];
            BinaryPrimitives.WriteInt64LittleEndian(stream, data.Length);
            BinaryPrimitives.WriteInt64LittleEndian(stream.AsSpan(8), (long)count * bs);
            if (hasRecord)
                records.Add((Key(owner, 6), [1, 0, 0, 0], null));
            holes = pieces.Where(p => p.Hole).Sum(p => (long)p.Count) * bs;
            return stream;
        }
        void Attribute(ulong inode, string name, ushort flags, byte[] value)
        {
            var key = Key(inode, 4, 2 + name.Length + 1);
            BinaryPrimitives.WriteInt16LittleEndian(key.AsSpan(8), (short)(name.Length + 1));
            Encoding.ASCII.GetBytes(name).CopyTo(key, 10);
            var bytes = new byte[4 + value.Length];
            BinaryPrimitives.WriteUInt16LittleEndian(bytes, flags);
            BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(2), (short)value.Length);
            value.CopyTo(bytes, 4);
            records.Add((key, bytes, null));
        }
        void Entry(ulong parent, string name, ulong inode, int type)
        {
            var utf8 = Encoding.UTF8.GetBytes(name);
            var start = o.PlainNames ? 10 : 12;
            var key = Key(parent, 9, start - 8 + utf8.Length + 1);
            if (o.PlainNames)
                BinaryPrimitives.WriteInt16LittleEndian(key.AsSpan(8), (short)(utf8.Length + 1));
            else
                BinaryPrimitives.WriteUInt32LittleEndian(key.AsSpan(8), (uint)(utf8.Length + 1) | Hash(name, !o.CaseSensitive) << 10);
            utf8.CopyTo(key, start);
            var value = new byte[18];
            BinaryPrimitives.WriteUInt64LittleEndian(value, inode);
            BinaryPrimitives.WriteUInt64LittleEndian(value.AsSpan(8), Nanoseconds(KnownTime));
            value[16] = (byte)type;
            records.Add((key, value, null));
        }
        void Inode(ulong inode, ulong parent, string name, DateTime time, ushort mode, byte[]? stream = null, ulong? data = null, uint flags = 0, ulong own = 0, int links = 1, string? path = null)
        {
            // Extended fields: the name, whose length needn't be a multiple of 8, the stream after it, and its holes' size.
            var utf8 = Encoding.UTF8.GetBytes(name + "\0");
            var sparse = stream is null ? 0 : holes;
            var fields = stream is null ? 1 : sparse > 0 ? 3 : 2;
            var value = new byte[96 + fields * 4 + (utf8.Length + 7 & ~7) + (stream?.Length ?? 0) + (sparse > 0 ? 8 : 0)];
            BinaryPrimitives.WriteUInt64LittleEndian(value, parent);
            BinaryPrimitives.WriteUInt64LittleEndian(value.AsSpan(8), data ?? inode);
            foreach (var (i, days) in new[] { -1, 0, 1, 1 }.Index())
                BinaryPrimitives.WriteUInt64LittleEndian(value.AsSpan(16 + i * 8), Nanoseconds(time.AddDays(days)));
            BinaryPrimitives.WriteUInt64LittleEndian(value.AsSpan(48), own | 0x8000 | (sparse > 0 ? 0x200u : 0));
            BinaryPrimitives.WriteInt32LittleEndian(value.AsSpan(56), links);
            BinaryPrimitives.WriteUInt32LittleEndian(value.AsSpan(68), flags);
            BinaryPrimitives.WriteUInt16LittleEndian(value.AsSpan(80), mode);
            BinaryPrimitives.WriteInt16LittleEndian(value.AsSpan(92), (short)fields);
            // The reference counts the fields' headers in too; what macOS writes, and 7-Zip checks, is the values alone.
            BinaryPrimitives.WriteInt16LittleEndian(value.AsSpan(94), (short)(value.Length - 96 - fields * 4));
            value[96] = 4;
            value[97] = 2;
            BinaryPrimitives.WriteInt16LittleEndian(value.AsSpan(98), (short)utf8.Length);
            utf8.CopyTo(value, 96 + fields * 4);
            if (stream is not null)
            {
                value[100] = 8;
                value[101] = 0x20;
                BinaryPrimitives.WriteInt16LittleEndian(value.AsSpan(102), (short)stream.Length);
                stream.CopyTo(value, 96 + fields * 4 + (utf8.Length + 7 & ~7));
            }
            if (sparse > 0)
            {
                value[104] = 13;
                value[105] = 8;
                value[106] = 8;
                BinaryPrimitives.WriteInt64LittleEndian(value.AsSpan(value.Length - 8), sparse);
            }
            records.Add((Key(inode, 3), value, path));
        }

        var folders = new Dictionary<string, ulong> { [""] = 2 };
        ulong Folder(string path)
        {
            if (folders.TryGetValue(path, out var known))
                return known;
            var (parent, name) = Place(path);
            var inode = folders[path] = inodes++;
            var time = entries.FirstOrDefault(e => e.IsFolder && e.Name.TrimEnd('/') == path)?.Time ?? KnownTime;
            Entry(parent, name, inode, 4);
            Inode(inode, parent, name, time, 0x41ED, path: path + "/");
            return inode;
        }
        (ulong Parent, string Name) Place(string path) =>
            (Folder(path.Contains('/') ? path[..path.LastIndexOf('/')] : ""), path[(path.LastIndexOf('/') + 1)..]);

        Entry(1, "root", 2, 4);
        Entry(1, "private-dir", 3, 4);
        Inode(2, 1, "root", KnownTime, 0x41ED, path: "/");
        Inode(3, 1, "private-dir", KnownTime, 0x41ED);
        foreach (var entry in entries)
        {
            if (entry.IsFolder)
            {
                Folder(entry.Name.TrimEnd('/'));
                continue;
            }
            var (parent, name) = Place(entry.Name);
            var inode = inodes++;
            var links = (o.HardLinks ?? []).Where(l => l.Target == entry.Name).ToList();
            Entry(parent, name, inode, 8);
            foreach (var link in links)
            {
                var (other, otherName) = Place(link.Name);
                Entry(other, otherName, inode, 8);
            }
            if (o.Compression == MacCompression.None || entry.Data!.Length == 0)
            {
                var data = o.Cloned ? inodes++ : inode;
                Inode(inode, parent, name, entry.Time, 0x81A4, Stream(data, entry.Data!), data, links: 1 + links.Count, path: entry.Name);
                continue;
            }
            Inode(inode, parent, name, entry.Time, 0x81A4, flags: 0x20, own: 0x40000, links: 1 + links.Count, path: entry.Name);
            BinaryPrimitives.WriteInt64LittleEndian(records[^1].Value.AsSpan(84), entry.Data.Length); // since macOS 10.15
            var (header, resources) = DecmpfsBuilder.Pack(entry.Data, o.Compression);
            Attribute(inode, "com.apple.decmpfs", 2, header);
            Attribute(inode, "com.apple.TextEncoding", 2, "utf-8;134217984"u8.ToArray());
            if (resources is not null)
            {
                var data = inodes++;
                Attribute(inode, "com.apple.ResourceFork", 1, [.. BitConverter.GetBytes(data), .. Stream(data, resources, hasRecord: false)]);
            }
        }
        if (o.Links)
        {
            void Extra(ulong parent, string name, ushort mode, int type, uint flags = 0, ulong own = 0)
            {
                var inode = inodes++;
                Entry(parent, name, inode, type);
                Inode(inode, parent, name, KnownTime, mode, flags: flags, own: own);
                if (type == 10)
                    Attribute(inode, "com.apple.fs.symlink", 6, "../../etc/hosts\0"u8.ToArray());
            }
            Extra(2, "link", 0xA1FF, 10);
            Extra(2, "null", 0x21A4, 2);
            Extra(2, "in the cloud.bin", 0x81A4, 8, flags: 0x40000000);
            Extra(2, "private file", 0x81A4, 8, own: 1);
            Extra(3, "record keeping", 0x81A4, 8);
        }

        // ───── The file tree, and the map that finds its nodes ─────
        records.Sort((a, b) => CompareKeys(a.Key, b.Key));
        var map = new List<(ulong Number, long Address)>();
        var next = numbers;
        var root = Tree(image, [.. records.Select(r => (r.Key, r.Value))], 14, Virtual, (0, 0), () => next++, map, out var places);
        numbers = next;
        if (index == 0)
        {
            foreach (var (i, record) in records.Index())
            {
                if (record.Path is not null)
                    layout.Records[record.Path] = places[i];
            }
            layout.Blocks["files"] = (int)map.Single(m => m.Number == root).Address * bs;
        }
        var mapAddress = ObjectMap(image, map, o.Older);
        // The trees of the volume's extents and snapshots, both empty.
        var (extents, snapshots) = (Tree(image, [], 15, Physical, (0, 0), null, [], out _), Tree(image, [], 16, Physical, (0, 0), null, [], out _));

        var super = new byte[bs];
        Header(super, number, Now, Virtual | 13);
        "APSB"u8.CopyTo(super.AsSpan(32));
        BinaryPrimitives.WriteUInt32LittleEndian(super.AsSpan(36), index);
        super[40] = 2;
        super[56] = (byte)(o.PlainNames ? 0 : o.CaseSensitive ? 8 : 1);
        BinaryPrimitives.WriteUInt32LittleEndian(super.AsSpan(116), Virtual | 2);
        BinaryPrimitives.WriteUInt32LittleEndian(super.AsSpan(120), Physical | 2);
        BinaryPrimitives.WriteUInt32LittleEndian(super.AsSpan(124), Physical | 2);
        BinaryPrimitives.WriteInt64LittleEndian(super.AsSpan(128), mapAddress);
        BinaryPrimitives.WriteUInt64LittleEndian(super.AsSpan(136), root);
        BinaryPrimitives.WriteUInt64LittleEndian(super.AsSpan(144), extents);
        BinaryPrimitives.WriteUInt64LittleEndian(super.AsSpan(152), snapshots);
        BinaryPrimitives.WriteUInt64LittleEndian(super.AsSpan(176), inodes);
        BinaryPrimitives.WriteInt32LittleEndian(super.AsSpan(184), entries.Count(e => !e.IsFolder));
        BinaryPrimitives.WriteInt32LittleEndian(super.AsSpan(192), folders.Count - 1);
        super.AsSpan(240, 16).Fill((byte)(0xA0 + index));
        BinaryPrimitives.WriteUInt64LittleEndian(super.AsSpan(256), Nanoseconds(KnownTime));
        super[264] = (byte)(o.Encrypted ? 8 : 1);
        "filee tests"u8.CopyTo(super.AsSpan(272));
        BinaryPrimitives.WriteUInt64LittleEndian(super.AsSpan(304), Nanoseconds(KnownTime));
        BinaryPrimitives.WriteUInt64LittleEndian(super.AsSpan(312), Now);
        Encoding.UTF8.GetBytes(label).CopyTo(super, 704);
        var address = image.Next++;
        image.Write(address, Seal(super));
        if (index == 0)
        {
            layout.Blocks["volume"] = (int)address * bs;
            layout.Blocks["volume map"] = (int)mapAddress * bs;
        }
        return address;
    }

    // ───────────────────────── Objects and trees ─────────────────────────

    /// <summary>An object map.</summary>
    /// <param name="older">Each object also has an entry of an older transaction, which leads to the wrong place.</param>
    private static long ObjectMap(Image image, List<(ulong Number, long Address)> objects, bool older)
    {
        static (byte[], byte[]) Entry(ulong number, ulong transaction, long address, int size)
        {
            var (key, value) = (new byte[16], new byte[16]);
            BinaryPrimitives.WriteUInt64LittleEndian(key, number);
            BinaryPrimitives.WriteUInt64LittleEndian(key.AsSpan(8), transaction);
            BinaryPrimitives.WriteInt32LittleEndian(value.AsSpan(4), size);
            BinaryPrimitives.WriteInt64LittleEndian(value.AsSpan(8), address);
            return (key, value);
        }
        var records = objects.OrderBy(e => e.Number).SelectMany(e => new[] { Entry(e.Number, 5, 0, image.BlockSize), Entry(e.Number, Now, e.Address, image.BlockSize) }).Where((_, i) => older || i % 2 == 1).ToList();
        var addresses = new List<(ulong, long)>();
        var root = Tree(image, records, 11, Physical, (16, 16), null, addresses, out _);
        var map = new byte[image.BlockSize];
        var address = image.Next++;
        Header(map, (ulong)address, Now, Physical | 11);
        map[32] = 1;
        BinaryPrimitives.WriteUInt32LittleEndian(map.AsSpan(40), Physical | 2);
        BinaryPrimitives.WriteUInt32LittleEndian(map.AsSpan(44), Physical | 2);
        BinaryPrimitives.WriteUInt64LittleEndian(map.AsSpan(48), root);
        image.Write(address, Seal(map));
        return address;
    }

    /// <summary>Writes a B-tree; returns its root's number (an address when <paramref name="number"/> is null).</summary>
    /// <param name="sizes">Fixed key and value sizes, or zeros.</param>
    /// <param name="nodes">Gets every node's number and address.</param>
    /// <param name="places">Where each record's value lies in the image.</param>
    private static ulong Tree(Image image, List<(byte[] Key, byte[] Value)> records, uint subtype, uint storage, (int Key, int Value) sizes,
        Func<ulong>? number, List<(ulong Number, long Address)> nodes, out int[] places)
    {
        places = new int[records.Count];
        var bs = image.BlockSize;
        var level = records;
        var (height, count, longestKey, longestValue) = (0, 0, records.Select(r => r.Key.Length).DefaultIfEmpty().Max(), records.Select(r => r.Value.Length).DefaultIfEmpty().Max());
        while (true)
        {
            static int Room((byte[] Key, byte[] Value) r) => (r.Key.Length + 7 & ~7) + (r.Value.Length + 7 & ~7);
            var isRoot = level.Sum(r => Room(r) + 8) + 56 + 40 + 64 <= bs;
            var above = new List<(byte[] Key, byte[] Value)>();
            for (var at = 0; at < level.Count || isRoot;)
            {
                var (first, used) = (at, 56 + 64);
                while (at < level.Count && used + Room(level[at]) + 8 <= bs - (isRoot ? 40 : 0))
                    used += Room(level[at++]) + 8;
                var node = new byte[bs];
                var address = image.Next++;
                var id = number?.Invoke() ?? (ulong)address;
                nodes.Add((id, address));
                count++;
                Header(node, id, Now, storage | (isRoot ? 2u : 3u), subtype);
                var isFixed = sizes.Key > 0;
                node[32] = (byte)((isRoot ? 1 : 0) | (height == 0 ? 2 : 0) | (isFixed ? 4 : 0));
                BinaryPrimitives.WriteInt16LittleEndian(node.AsSpan(34), (short)height);
                BinaryPrimitives.WriteInt32LittleEndian(node.AsSpan(36), at - first);
                // The table of contents has room to spare, as Apple's has.
                var table = ((at - first) * (isFixed ? 4 : 8) + 32 + 7) & ~7;
                BinaryPrimitives.WriteInt16LittleEndian(node.AsSpan(42), (short)table);
                var (keyAt, valueAt) = (0, 0);
                var end = isRoot ? bs - 40 : bs;
                for (var i = first; i < at; i++)
                {
                    var (key, value) = level[i];
                    valueAt += value.Length + 7 & ~7;
                    key.CopyTo(node, 56 + table + keyAt);
                    value.CopyTo(node, end - valueAt);
                    if (height == 0)
                        places[i] = (int)address * bs + end - valueAt;
                    var entry = node.AsSpan(56 + (i - first) * (isFixed ? 4 : 8));
                    BinaryPrimitives.WriteInt16LittleEndian(entry, (short)keyAt);
                    if (isFixed)
                    {
                        BinaryPrimitives.WriteUInt16LittleEndian(entry[2..], (ushort)valueAt);
                    }
                    else
                    {
                        BinaryPrimitives.WriteInt16LittleEndian(entry[2..], (short)key.Length);
                        BinaryPrimitives.WriteUInt16LittleEndian(entry[4..], (ushort)valueAt);
                        BinaryPrimitives.WriteInt16LittleEndian(entry[6..], (short)value.Length);
                    }
                    keyAt += key.Length + 7 & ~7;
                }
                BinaryPrimitives.WriteInt16LittleEndian(node.AsSpan(44), (short)keyAt);
                BinaryPrimitives.WriteUInt16LittleEndian(node.AsSpan(46), (ushort)(end - valueAt - 56 - table - keyAt));
                node.AsSpan(48, 2).Fill(0xFF);
                node.AsSpan(52, 2).Fill(0xFF);
                if (isRoot)
                {
                    var info = node.AsSpan(bs - 40);
                    BinaryPrimitives.WriteUInt32LittleEndian(info, storage == Physical ? 0x10u : 0);
                    BinaryPrimitives.WriteInt32LittleEndian(info[4..], bs);
                    BinaryPrimitives.WriteInt32LittleEndian(info[8..], sizes.Key);
                    BinaryPrimitives.WriteInt32LittleEndian(info[12..], sizes.Value);
                    BinaryPrimitives.WriteInt32LittleEndian(info[16..], longestKey);
                    BinaryPrimitives.WriteInt32LittleEndian(info[20..], longestValue);
                    BinaryPrimitives.WriteInt32LittleEndian(info[24..], records.Count);
                    BinaryPrimitives.WriteInt32LittleEndian(info[32..], count);
                }
                image.Write(address, Seal(node));
                if (isRoot)
                    return id;
                above.Add((level[first].Key, BitConverter.GetBytes(id)));
            }
            level = above;
            height++;
        }
    }

    private static byte[] Key(ulong number, int kind, int more = 0)
    {
        var key = new byte[8 + more];
        BinaryPrimitives.WriteUInt64LittleEndian(key, number | (ulong)kind << 60);
        return key;
    }

    private static int CompareKeys(byte[] a, byte[] b)
    {
        const ulong mask = 0x0FFF_FFFF_FFFF_FFFF;
        var (x, y) = (BinaryPrimitives.ReadUInt64LittleEndian(a), BinaryPrimitives.ReadUInt64LittleEndian(b));
        var order = (x & mask).CompareTo(y & mask);
        if (order == 0)
            order = (x >> 60).CompareTo(y >> 60);
        if (order != 0 || a.Length < 10 || b.Length < 10)
            return order;
        return (x >> 60) switch
        {
            8 => BinaryPrimitives.ReadUInt64LittleEndian(a.AsSpan(8)).CompareTo(BinaryPrimitives.ReadUInt64LittleEndian(b.AsSpan(8))),
            9 when a.Length >= 12 && b.Length >= 12 => BinaryPrimitives.ReadUInt32LittleEndian(a.AsSpan(8)).CompareTo(BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(8))),
            _ => a.AsSpan(10).SequenceCompareTo(b.AsSpan(10)),
        };
    }

    private static void Header(byte[] block, ulong number, ulong transaction, uint type, uint subtype = 0)
    {
        BinaryPrimitives.WriteUInt64LittleEndian(block.AsSpan(8), number);
        BinaryPrimitives.WriteUInt64LittleEndian(block.AsSpan(16), transaction);
        BinaryPrimitives.WriteUInt32LittleEndian(block.AsSpan(24), type);
        BinaryPrimitives.WriteUInt32LittleEndian(block.AsSpan(28), subtype);
    }

    /// <summary>Sets an object's checksum: Fletcher 64 of its words after it.</summary>
    public static byte[] Seal(byte[] block)
    {
        Seal(block.AsSpan());
        return block;
    }

    public static void Seal(Span<byte> block)
    {
        ulong a = 0, b = 0;
        for (var i = 8; i < block.Length; i += 4)
        {
            a = (a + BinaryPrimitives.ReadUInt32LittleEndian(block[i..])) % 0xFFFFFFFF;
            b = (b + a) % 0xFFFFFFFF;
        }
        var low = 0xFFFFFFFF - (a + b) % 0xFFFFFFFF;
        var high = 0xFFFFFFFF - (a + low) % 0xFFFFFFFF;
        BinaryPrimitives.WriteUInt64LittleEndian(block, high << 32 | low);
    }

    /// <summary>The hash in a folder entry's key: CRC-32C over the decomposed name in UTF-32, its low 22 bits.</summary>
    private static uint Hash(string name, bool ignoreCase)
    {
        var text = name.Normalize(NormalizationForm.FormD);
        var crc = 0xFFFFFFFFu;
        foreach (var b in Encoding.UTF32.GetBytes(ignoreCase ? text.ToLowerInvariant() : text))
        {
            crc ^= b;
            for (var i = 0; i < 8; i++)
                crc = (crc & 1) != 0 ? crc >> 1 ^ 0x82F63B78 : crc >> 1;
        }
        return crc & 0x3FFFFF;
    }

    private static ulong Nanoseconds(DateTime time) => (ulong)(time.ToUniversalTime() - DateTime.UnixEpoch).Ticks * 100;

    /// <summary>The blocks written so far.</summary>
    private sealed class Image(int blockSize)
    {
        private readonly MemoryStream _bytes = new();

        public int BlockSize => blockSize;

        public long Next { get; set; }

        public void Write(long address, ReadOnlySpan<byte> data)
        {
            _bytes.Position = address * blockSize;
            _bytes.Write(data);
        }

        public byte[] ToArray()
        {
            _bytes.SetLength(Next * blockSize);
            return _bytes.ToArray();
        }
    }
}
