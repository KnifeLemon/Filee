// Reads APFS containers (disk images of macOS 10.13 and later), written from Apple's "Apple File System Reference". Only
// what reading the files needs, and only volumes that aren't encrypted: every volume as it is now, not its snapshots.
// Everything is little endian; a block is 4 to 64 KB, an object's address its first block.
//
//   Object: checksum u64 at 0 (Fletcher 64 of the rest), number u64 at 8, transaction u64 at 16, type u32 at 24.
//   Container superblock (block 0, a copy): "NXSB" at 32, block size u32 at 36, block count u64 at 40, incompatible
//     features u64 at 64, blocks of the checkpoint descriptor area u32 at 104 and its first one u64 at 112, object map
//     u64 at 160, number of volume slots u32 at 180, the volumes' object numbers u64 from 184. The newest valid copy
//     in the checkpoint descriptor area is the one that counts.
//   Object map: the address of its tree u64 at 48. Key: object u64, transaction u64; value: flags u32 (1 deleted, 4
//     encrypted), size u32, address u64. An object is the entry with the greatest transaction not after the current.
//   Volume superblock: "APSB" at 32, incompatible features u64 at 56 (1 and 8: names are hashed; 0x20 sealed), object
//     map address u64 at 128, file tree's object number u64 at 136, flags u64 at 264 (1: not encrypted), name at 704.
//   B-tree node: flags u16 at 32 (1 root, 2 leaf, 4 sizes are fixed), level u16 at 34, count u32 at 36, table of
//     contents (offset and length u16 at 40, counted from 56). The keys follow it; values are counted back from the
//     node's end, in a root from the 40 bytes about the tree there (node size u32 at 4, key and value size u32 at 8 and
//     12). The table holds each record's key and value offset, and their lengths unless the sizes are fixed.
//   File tree: keys start with u64 (object number, the record's kind in the top four bits). Kind 3, inode: number of
//     its data u64 at 8, changed u64 at 24 (nanoseconds since 1970), flags u64 at 48 (1: the system's own), BSD flags
//     u32 at 68, mode u16 at 80, extended fields from 92 (kind 8 starts with the data's size). Kind 4, extended
//     attribute: name length u16 at 8, name from 10; value: flags u16 (1: in a data stream: its number u64 and size u64;
//     2: here), length u16, data from 4. Kind 8, extent: place in the file u64 at 8; value: length u64 (low 56 bits),
//     first block u64 (0: a hole). Kind 9, folder entry: name length (hashed: u32 at 8, low ten bits, name from 12; else
//     u16 at 8, name from 10); value: the inode's number u64.
//
// The file tree's leaves are read once in order; a file's extents and compression are looked up as it is read. A
// container with several volumes gives each a folder "<number> <name>". Hard links are entries with the same inode, each
// unpacked. Left out: symbolic links, devices, the system's own files, and files whose content is only in iCloud. Files
// macOS keeps compressed are read through DiskImageDecmpfs. An encrypted volume refuses the container; sealed system
// volumes, Fusion drives and containers of macOS 10.12 are left to 7-Zip.
//
// Every object is checked against its checksum, the container's blocks and the kind it must be; every offset against
// its node; a tree's levels must go down by one and no node may come twice; folders are checked against a depth and
// loops, and a folder no path from the root reaches is damage.

using System.Buffers.Binary;
using System.Text;

namespace Filee.Engines.Archives;

/// <summary>One APFS container, read in-process.</summary>
internal sealed class DiskImageApfs
{
    private const int MaxDepth = 128;
    private const int MaxTreeLevel = 16;
    private const int CachedNodes = 256;
    private const int MaxCheckpointBlocks = 1 << 16;
    private const int MaxVolumes = 100;
    private const int HeaderSize = 56, TreeInfoSize = 40;

    private const ushort TypeSuperblock = 1, TypeTree = 2, TypeTreeNode = 3, TypeObjectMap = 11, TypeVolume = 13;
    private const int KindInode = 3, KindAttribute = 4, KindExtent = 8, KindEntry = 9;
    private const ulong ObjectMask = 0x0FFF_FFFF_FFFF_FFFF;
    private const ulong RootParent = 1, RootFolder = 2, FirstUserInode = 16;

    /// <summary>Added to the reserved numbers on the system volume of a volume group.</summary>
    private const ulong SystemMark = 0x0800_0000_0000_0000;

    private const string ResourceForkName = "com.apple.ResourceFork";

    private readonly Stream _volume;
    private readonly string _name;
    private readonly int _blockSize;
    private readonly long _blocks;
    private readonly ulong _transaction;
    private readonly List<ApfsVolume> _volumes = [];
    private readonly Dictionary<long, byte[]> _cache = [];

    /// <summary>The volume's name when the container has only one.</summary>
    public string? Label => _volumes.Count == 1 ? _volumes[0].Label : null;

    /// <summary>An APFS container superblock.</summary>
    public static bool Detect(ReadOnlySpan<byte> head) => head.Length >= 512 && head.Slice(32, 4).SequenceEqual("NXSB"u8);

    public DiskImageApfs(Stream volume, string archiveName)
    {
        _volume = volume;
        _name = archiveName;
        var head = DiskImagePartitions.ReadAt(volume, 0, 4096);
        if (head.Length < 4096 || !Detect(head))
            throw Damaged("invalid container superblock");
        var blockSize = BinaryPrimitives.ReadUInt32LittleEndian(head.AsSpan(36));
        _blocks = BinaryPrimitives.ReadInt64LittleEndian(head.AsSpan(40));
        if (blockSize is < 4096 or > 65536 || !uint.IsPow2(blockSize) || _blocks <= 0 || _blocks > long.MaxValue / blockSize)
            throw Damaged("invalid container superblock");
        _blockSize = (int)blockSize;

        var super = Newest(head);
        _transaction = Transaction(super);
        const ulong version1 = 1, fusion = 0x100;
        var features = BinaryPrimitives.ReadUInt64LittleEndian(super.AsSpan(64));
        if ((features & version1) != 0)
            throw new NotSupportedException("APFS disks of macOS 10.12");
        if ((features & fusion) != 0)
            throw new NotSupportedException("APFS Fusion drives");
        var map = OpenMap(BinaryPrimitives.ReadInt64LittleEndian(super.AsSpan(160)));
        var slots = Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(super.AsSpan(180)), MaxVolumes);
        for (var i = 0; i < slots; i++)
        {
            var number = BinaryPrimitives.ReadUInt64LittleEndian(super.AsSpan(184 + i * 8));
            if (number != 0)
                _volumes.Add(OpenVolume(ReadObject(Address(map, number), TypeVolume)));
        }
        if (_volumes.Count == 0)
            throw Damaged("it holds no volume");
    }

    private Exception Damaged(string detail) => ArchiveSafety.Damaged(_name, detail);

    // ───────── Objects ─────────

    private static ulong Transaction(byte[] block) => BinaryPrimitives.ReadUInt64LittleEndian(block.AsSpan(16));

    private byte[] ReadBlock(long address)
    {
        if (address < 0 || address >= _blocks)
            throw Damaged("a block number lies outside the volume");
        var block = DiskImagePartitions.ReadAt(_volume, address * _blockSize, _blockSize);
        return block.Length == _blockSize ? block : throw Damaged("a block lies beyond the end of the image");
    }

    /// <summary>The object at <paramref name="address"/>, whose checksum and type must be right.</summary>
    private byte[] ReadObject(long address, ushort type, ushort otherType = 0)
    {
        if (_cache.TryGetValue(address, out var block))
            return IsType(block) ? block : throw Damaged("an object is not of the kind it should be");
        block = ReadBlock(address);
        if (!ChecksumFits(block))
            throw Damaged("an object's checksum is wrong");
        if (!IsType(block))
            throw Damaged("an object is not of the kind it should be");
        if (_cache.Count >= CachedNodes)
            _cache.Clear();
        return _cache[address] = block;

        bool IsType(byte[] b) => BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(24)) is var t && (t == type || otherType != 0 && t == otherType);
    }

    private static bool ChecksumFits(ReadOnlySpan<byte> block) => BinaryPrimitives.ReadUInt64LittleEndian(block) == Checksum(block[8..]);

    /// <summary>Fletcher 64 over 32-bit words, as APFS stores it (so that the sums over all of the object are zero).</summary>
    private static ulong Checksum(ReadOnlySpan<byte> bytes)
    {
        const ulong modulus = 0xFFFFFFFF;
        ulong low = 0, high = 0;
        for (var i = 0; i + 4 <= bytes.Length; i += 4)
        {
            low = (low + BinaryPrimitives.ReadUInt32LittleEndian(bytes[i..])) % modulus;
            high = (high + low) % modulus;
        }
        var first = modulus - (low + high) % modulus;
        var second = modulus - (low + first) % modulus;
        return second << 32 | first;
    }

    /// <summary>The valid container superblock of the latest transaction: in the checkpoint area, or block 0 itself.</summary>
    private byte[] Newest(byte[] head)
    {
        var count = BinaryPrimitives.ReadUInt32LittleEndian(head.AsSpan(104));
        var start = BinaryPrimitives.ReadInt64LittleEndian(head.AsSpan(112));
        if ((count & 0x80000000) != 0)
            throw new NotSupportedException("APFS disks with a scattered checkpoint area");
        if (count > MaxCheckpointBlocks || start < 0 || start > _blocks - count)
            throw Damaged("invalid container superblock");
        byte[]? newest = ReadBlock(0);
        if (!ChecksumFits(newest))
            newest = null;
        for (var i = 0u; i < count; i++)
        {
            var block = DiskImagePartitions.ReadAt(_volume, (start + i) * _blockSize, _blockSize);
            if (block.Length == _blockSize && Detect(block) && BinaryPrimitives.ReadUInt16LittleEndian(block.AsSpan(24)) == TypeSuperblock
                && (newest is null || Transaction(block) > Transaction(newest)) && ChecksumFits(block)
                && BinaryPrimitives.ReadUInt32LittleEndian(block.AsSpan(36)) == _blockSize)
                newest = block;
        }
        return newest ?? throw Damaged("no container superblock is valid");
    }

    // ───────── B-trees ─────────

    /// <summary>A B-tree: where its root is, and the map its nodes' numbers are looked up in (null: they are addresses).</summary>
    private sealed record Tree(long Root, Tree? Map, int KeySize, int ValueSize);

    /// <summary>One record: its key and value within a node.</summary>
    private readonly record struct Record(byte[] Node, int Key, int KeyLength, int Value, int ValueLength)
    {
        public ReadOnlySpan<byte> KeySpan => Node.AsSpan(Key, KeyLength);
        public ReadOnlySpan<byte> ValueSpan => Node.AsSpan(Value, ValueLength);
    }

    private delegate int KeyOrder(ReadOnlySpan<byte> key);

    private Tree OpenMap(long address) =>
        OpenTree(BinaryPrimitives.ReadInt64LittleEndian(ReadObject(address, TypeObjectMap).AsSpan(48)), null);

    private Tree OpenTree(long root, Tree? map)
    {
        var info = ReadObject(root, TypeTree).AsSpan(_blockSize - TreeInfoSize);
        var (keySize, valueSize) = (BinaryPrimitives.ReadUInt32LittleEndian(info[8..]), BinaryPrimitives.ReadUInt32LittleEndian(info[12..]));
        if (BinaryPrimitives.ReadUInt32LittleEndian(info[4..]) != _blockSize)
            throw new NotSupportedException("APFS trees with nodes of several blocks");
        if (keySize > _blockSize || valueSize > _blockSize)
            throw Damaged("a tree's header is out of bounds");
        return new Tree(root, map, (int)keySize, (int)valueSize);
    }

    private static int Level(byte[] node) => BinaryPrimitives.ReadUInt16LittleEndian(node.AsSpan(34));

    private int Count(byte[] node)
    {
        var count = BinaryPrimitives.ReadUInt32LittleEndian(node.AsSpan(36));
        return count <= _blockSize / 4 ? (int)count : throw Damaged("a tree node is out of bounds");
    }

    private byte[] ReadNode(long address, int level)
    {
        var node = ReadObject(address, TypeTreeNode, TypeTree);
        var flags = BinaryPrimitives.ReadUInt16LittleEndian(node.AsSpan(32));
        if (Level(node) != level || level > MaxTreeLevel || (flags & 2) != 0 != (level == 0) || (flags & 0x10) != 0)
            throw Damaged("a tree node is not at its level");
        return node;
    }

    private Record At(Tree tree, byte[] node, int index)
    {
        var bytes = node.AsSpan();
        var flags = BinaryPrimitives.ReadUInt16LittleEndian(bytes[32..]);
        var isFixed = (flags & 4) != 0;
        var end = (flags & 1) != 0 ? _blockSize - TreeInfoSize : _blockSize;
        var table = HeaderSize + BinaryPrimitives.ReadUInt16LittleEndian(bytes[40..]);
        var keys = table + BinaryPrimitives.ReadUInt16LittleEndian(bytes[42..]);
        var entry = table + index * (isFixed ? 4 : 8);
        if (entry + (isFixed ? 4 : 8) > Math.Min(keys, end))
            throw Damaged("a tree node is out of bounds");
        int key = BinaryPrimitives.ReadUInt16LittleEndian(bytes[entry..]), keyLength, value, valueLength;
        if (isFixed)
        {
            value = BinaryPrimitives.ReadUInt16LittleEndian(bytes[(entry + 2)..]);
            (keyLength, valueLength) = (tree.KeySize, Level(node) > 0 ? 8 : tree.ValueSize);
        }
        else
        {
            keyLength = BinaryPrimitives.ReadUInt16LittleEndian(bytes[(entry + 2)..]);
            value = BinaryPrimitives.ReadUInt16LittleEndian(bytes[(entry + 4)..]);
            valueLength = BinaryPrimitives.ReadUInt16LittleEndian(bytes[(entry + 6)..]);
        }
        if (value == 0xFFFF)
            (value, valueLength) = (0, 0); // a key without a value
        if (keys + key + keyLength > end || value > end - keys || valueLength > value)
            throw Damaged("a tree record is out of bounds");
        return new Record(node, keys + key, keyLength, end - value, valueLength);
    }

    /// <summary>The address of the node an index record leads to.</summary>
    private long Child(Tree tree, Record record)
    {
        if (record.ValueLength < 8)
            throw Damaged("a tree record is out of bounds");
        var number = BinaryPrimitives.ReadUInt64LittleEndian(record.ValueSpan);
        return tree.Map is null ? number <= long.MaxValue ? (long)number : throw Damaged("a block number lies outside the volume") : Address(tree.Map, number);
    }

    /// <summary>The last record whose key is not after the one <paramref name="compare"/> looks for, or null.</summary>
    private Record? Find(Tree tree, KeyOrder compare)
    {
        var address = tree.Root;
        for (var level = Level(ReadObject(address, TypeTree)); ; level--)
        {
            var node = ReadNode(address, level);
            var (low, high, found) = (0, Count(node) - 1, -1);
            while (low <= high)
            {
                var middle = (low + high) / 2;
                if (compare(At(tree, node, middle).KeySpan) > 0)
                    high = middle - 1;
                else
                    (found, low) = (middle, middle + 1);
            }
            if (found < 0)
                return null;
            var record = At(tree, node, found);
            if (level == 0)
                return record;
            address = Child(tree, record);
        }
    }

    /// <summary>Every record of a tree in order.</summary>
    private IEnumerable<Record> Records(Tree tree, CancellationToken cancellationToken)
    {
        var seen = new HashSet<long>();
        var stack = new Stack<(long Address, int Level)>();
        stack.Push((tree.Root, Level(ReadObject(tree.Root, TypeTree))));
        while (stack.TryPop(out var at))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!seen.Add(at.Address))
                throw Damaged("a tree's nodes form a loop");
            var node = ReadNode(at.Address, at.Level);
            var count = Count(node);
            if (at.Level == 0)
            {
                for (var i = 0; i < count; i++)
                    yield return At(tree, node, i);
                continue;
            }
            for (var i = count - 1; i >= 0; i--)
                stack.Push((Child(tree, At(tree, node, i)), at.Level - 1));
        }
    }

    /// <summary>Where object <paramref name="number"/> lies now.</summary>
    private long Address(Tree map, ulong number)
    {
        var record = Find(map, key =>
        {
            if (key.Length < 16)
                return -1;
            var order = BinaryPrimitives.ReadUInt64LittleEndian(key).CompareTo(number);
            return order != 0 ? order : BinaryPrimitives.ReadUInt64LittleEndian(key[8..]).CompareTo(_transaction);
        });
        if (record is not { KeyLength: >= 16, ValueLength: >= 16 } r || BinaryPrimitives.ReadUInt64LittleEndian(r.KeySpan) != number)
            throw Damaged("an object is missing");
        const uint deleted = 1, encrypted = 4;
        var flags = BinaryPrimitives.ReadUInt32LittleEndian(r.ValueSpan);
        if ((flags & deleted) != 0)
            throw Damaged("an object is missing");
        if ((flags & encrypted) != 0)
            throw ArchiveSafety.Encrypted(_name);
        return BinaryPrimitives.ReadInt64LittleEndian(r.ValueSpan[8..]);
    }

    // ───────── Volumes ─────────

    private sealed record ApfsVolume(string? Label, Tree Files, bool HashedNames);

    private ApfsVolume OpenVolume(byte[] super)
    {
        const ulong unencrypted = 1, caseInsensitive = 1, normalizationInsensitive = 8, isSealed = 0x20;
        if (!super.AsSpan(32, 4).SequenceEqual("APSB"u8))
            throw Damaged("invalid volume superblock");
        if ((BinaryPrimitives.ReadUInt64LittleEndian(super.AsSpan(264)) & unencrypted) == 0)
            throw ArchiveSafety.Encrypted(_name);
        var features = BinaryPrimitives.ReadUInt64LittleEndian(super.AsSpan(56));
        if ((features & isSealed) != 0)
            throw new NotSupportedException("sealed APFS system volumes");
        var map = OpenMap(BinaryPrimitives.ReadInt64LittleEndian(super.AsSpan(128)));
        var files = OpenTree(Address(map, BinaryPrimitives.ReadUInt64LittleEndian(super.AsSpan(136))), map);
        var name = super.AsSpan(704, 256);
        var end = name.IndexOf((byte)0);
        var label = Encoding.UTF8.GetString(end < 0 ? name : name[..end]).Trim();
        return new ApfsVolume(label.Length > 0 && !label.Any(char.IsControl) ? Compose(label) : null, files,
            (features & (caseInsensitive | normalizationInsensitive)) != 0);
    }

    private static string Compose(string name)
    {
        try
        {
            return name.Normalize(NormalizationForm.FormC);
        }
        catch (ArgumentException)
        {
            return name;
        }
    }

    private enum Kind
    {
        File,
        Folder,
        LeftOut,
        Hidden,
    }

    /// <summary>What an inode says of a file or folder.</summary>
    private sealed class Inode
    {
        public Kind Kind { get; init; }
        public ulong Data { get; init; }
        public bool Compressed { get; init; }
        public long Size { get; set; }
        public DateTime? Modified { get; init; }
    }

    /// <summary>
    /// The files and folders below the root of every volume, their paths under <paramref name="prefix"/> ("" for the
    /// top), counted against <paramref name="nodes"/>' limit.
    /// </summary>
    public void Walk(string prefix, List<DiskImageNode> nodes, NameTally names, CancellationToken cancellationToken)
    {
        if (_volumes.Count == 1)
        {
            Walk(_volumes[0], prefix, nodes, names, cancellationToken);
            return;
        }
        for (var i = 0; i < _volumes.Count; i++)
        {
            var folder = $"{i + 1} {(_volumes[i].Label ?? "").Replace('/', '_').Replace('\\', '_')}".TrimEnd();
            var path = prefix.Length == 0 ? folder : prefix + "/" + folder;
            nodes.Add(new DiskImageNode(path, true, false, 0, null, null));
            Walk(_volumes[i], path, nodes, names, cancellationToken);
        }
    }

    private void Walk(ApfsVolume volume, string prefix, List<DiskImageNode> nodes, NameTally names, CancellationToken cancellationToken)
    {
        var (inodes, folders) = ReadFiles(volume, names, cancellationToken);
        var root = inodes.ContainsKey(RootFolder) ? RootFolder : RootFolder | SystemMark;
        if (!inodes.TryGetValue(root, out var top) || top.Kind != Kind.Folder)
            throw Damaged("the root folder is missing");
        var visited = new HashSet<ulong> { root };
        var stack = new Stack<(ulong Folder, string? Path, int Depth)>();
        // The reserved numbers (the root's own parent, the private folder, purgeable files) hold nothing of the user's.
        foreach (var reserved in folders.Keys.Where(f => (f & ~SystemMark) < FirstUserInode && f != root))
        {
            visited.Add(reserved);
            stack.Push((reserved, null, 0));
        }
        stack.Push((root, prefix, 0));
        while (stack.TryPop(out var at))
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var (name, number) in folders.GetValueOrDefault(at.Folder) ?? [])
            {
                if (!inodes.TryGetValue(number, out var inode))
                {
                    if (at.Path is null)
                        continue;
                    throw Damaged("a folder entry leads to nothing");
                }
                var path = at.Path is null || inode.Kind == Kind.Hidden ? null : at.Path.Length == 0 ? name : at.Path + "/" + name;
                if (path is not null)
                {
                    if (nodes.Count >= ArchiveSafety.EntryLimit)
                        throw ArchiveSafety.TooManyEntries(_name);
                    names.Add(path);
                    nodes.Add(inode.Kind switch
                    {
                        Kind.LeftOut => new DiskImageNode(path, false, true, 0, inode.Modified, null),
                        Kind.Folder => new DiskImageNode(path, true, false, 0, inode.Modified, null),
                        _ => new DiskImageNode(path, false, false, inode.Size, inode.Modified, () => Open(volume, number, inode)),
                    });
                }
                if (inode.Kind is Kind.File or Kind.LeftOut || !folders.ContainsKey(number))
                    continue;
                if (at.Path is null && visited.Contains(number))
                    continue; // the root in its own parent
                if (!visited.Add(number))
                    throw Damaged("its folders form a loop");
                if (at.Depth >= MaxDepth)
                    throw Damaged("the folders are nested too deeply");
                stack.Push((number, path, at.Depth + 1));
            }
        }
        if (folders.Keys.Any(f => !visited.Contains(f)))
            throw Damaged("some of its folders form a loop or lie in no folder");
    }

    /// <summary>The inodes and folder entries of a volume.</summary>
    private (Dictionary<ulong, Inode> Inodes, Dictionary<ulong, List<(string Name, ulong Inode)>> Folders) ReadFiles(ApfsVolume volume,
        NameTally names, CancellationToken cancellationToken)
    {
        var inodes = new Dictionary<ulong, Inode>();
        var folders = new Dictionary<ulong, List<(string, ulong)>>();
        var count = 0;
        foreach (var record in Records(volume.Files, cancellationToken))
        {
            var key = record.KeySpan;
            var value = record.ValueSpan;
            if (key.Length < 8)
                throw Damaged("a file record is out of bounds");
            var id = BinaryPrimitives.ReadUInt64LittleEndian(key);
            var (number, kind) = (id & ObjectMask, (int)(id >> 60));
            switch (kind)
            {
                case KindInode:
                    if (inodes.Count > ArchiveSafety.EntryLimit + (int)FirstUserInode)
                        throw ArchiveSafety.TooManyEntries(_name);
                    inodes[number] = ReadInode(value);
                    break;
                case KindAttribute when inodes.TryGetValue(number, out var inode) && inode.Compressed
                                        && AttributeName(key).SequenceEqual("com.apple.decmpfs"u8):
                    inode.Size = DiskImageDecmpfs.SizeOf(Embedded(value), _name);
                    break;
                case KindEntry:
                    {
                        var start = volume.HashedNames ? 12 : 10;
                        if (key.Length < start || value.Length < 8)
                            throw Damaged("a folder entry is out of bounds");
                        var length = BinaryPrimitives.ReadUInt16LittleEndian(key[8..]) & (volume.HashedNames ? 0x3FF : 0xFFFF);
                        if (length < 2 || length > key.Length - start)
                            throw Damaged("a folder entry is out of bounds");
                        if (++count > ArchiveSafety.EntryLimit)
                            throw ArchiveSafety.TooManyEntries(_name);
                        var name = Compose(Encoding.UTF8.GetString(key.Slice(start, length - 1)).Replace('/', '_').Replace('\0', '_'));
                        names.Add(name);
                        if (!folders.TryGetValue(number, out var list))
                            folders[number] = list = [];
                        if (name is not ("." or ".."))
                            list.Add((name, BinaryPrimitives.ReadUInt64LittleEndian(value)));
                        break;
                    }
            }
        }
        return (inodes, folders);
    }

    private Inode ReadInode(ReadOnlySpan<byte> value)
    {
        const int isPrivate = 1;
        const uint compressed = 0x20, inCloud = 0x40000000;
        if (value.Length < 92)
            throw Damaged("a file's inode is out of bounds");
        var mode = BinaryPrimitives.ReadUInt16LittleEndian(value[80..]) & 0xF000;
        var flags = BinaryPrimitives.ReadUInt32LittleEndian(value[68..]);
        long size = 0;
        if (value.Length >= 96)
        {
            int fields = BinaryPrimitives.ReadUInt16LittleEndian(value[92..]);
            var data = 96 + fields * 4;
            for (var i = 0; i < fields; i++)
            {
                if (data > value.Length)
                    throw Damaged("a file's inode is out of bounds");
                var field = value[(96 + i * 4)..];
                int length = BinaryPrimitives.ReadUInt16LittleEndian(field[2..]);
                if (length > value.Length - data)
                    throw Damaged("a file's inode is out of bounds");
                if (field[0] == 8 && length >= 8)
                    size = BinaryPrimitives.ReadInt64LittleEndian(value[data..]);
                data += (length + 7) & ~7;
            }
        }
        if (size < 0)
            throw Damaged("a file's size is out of bounds");
        var kind = (BinaryPrimitives.ReadUInt64LittleEndian(value[48..]) & isPrivate) != 0 ? Kind.Hidden
            : mode == 0x4000 ? Kind.Folder
            : mode != 0x8000 || (flags & inCloud) != 0 ? Kind.LeftOut // links, devices; content that isn't on the disk
            : Kind.File;
        return new Inode
        {
            Kind = kind,
            Data = BinaryPrimitives.ReadUInt64LittleEndian(value[8..]),
            Compressed = kind == Kind.File && (flags & compressed) != 0 && size == 0,
            Size = size,
            Modified = Time(BinaryPrimitives.ReadUInt64LittleEndian(value[24..])),
        };
    }

    private static DateTime? Time(ulong nanoseconds)
    {
        var time = DateTime.UnixEpoch.AddTicks((long)(nanoseconds / 100)).ToLocalTime(); // at most the year 2554
        return time.Year < 1980 ? null : time;
    }

    // ───────── Data ─────────

    private Stream Open(ApfsVolume volume, ulong number, Inode inode)
    {
        if (!inode.Compressed)
            return new FileData(this, volume, inode.Data, inode.Size);
        var header = Embedded(Attribute(volume, number, DiskImageDecmpfs.AttributeName) ?? throw Damaged("a compressed file's header is missing"));
        Stream? fork = null;
        if (Attribute(volume, number, ResourceForkName) is { } resources)
        {
            if ((resources[0] & 1) == 0)
            {
                fork = new MemoryStream(Embedded(resources), writable: false);
            }
            else
            {
                var size = resources.Length < 20 ? -1 : BinaryPrimitives.ReadInt64LittleEndian(resources.AsSpan(12));
                if (size < 0)
                    throw Damaged("an extended attribute is out of bounds");
                fork = new FileData(this, volume, BinaryPrimitives.ReadUInt64LittleEndian(resources.AsSpan(4)), size);
            }
        }
        return new DiskImageDecmpfs(header, fork, _name);
    }

    /// <summary>The name in an extended attribute's key, without its closing zero.</summary>
    private static ReadOnlySpan<byte> AttributeName(ReadOnlySpan<byte> key)
    {
        if (key.Length < 10)
            return [];
        int length = BinaryPrimitives.ReadUInt16LittleEndian(key[8..]);
        return key.Slice(10, Math.Clamp(length - 1, 0, key.Length - 10));
    }

    /// <summary>The value of an extended attribute that lies in its record.</summary>
    private byte[] Embedded(ReadOnlySpan<byte> value)
    {
        if (value.Length < 4 || (value[0] & 2) == 0 || BinaryPrimitives.ReadUInt16LittleEndian(value[2..]) > value.Length - 4)
            throw Damaged("an extended attribute is out of bounds");
        return value.Slice(4, BinaryPrimitives.ReadUInt16LittleEndian(value[2..])).ToArray();
    }

    /// <summary>The record of an extended attribute, or null.</summary>
    private byte[]? Attribute(ApfsVolume volume, ulong number, string name)
    {
        var wanted = Encoding.ASCII.GetBytes(name);
        var id = number | (ulong)KindAttribute << 60;
        var record = Find(volume.Files, key =>
        {
            var order = Compare(key, id);
            return order != 0 ? order : AttributeName(key).SequenceCompareTo(wanted);
        });
        return record is { ValueLength: >= 4 } r && Compare(r.KeySpan, id) == 0 && AttributeName(r.KeySpan).SequenceEqual(wanted) ? r.ValueSpan.ToArray() : null;
    }

    /// <summary>How a file record's key compares with an object and kind: by object first.</summary>
    private static int Compare(ReadOnlySpan<byte> key, ulong id)
    {
        if (key.Length < 8)
            return -1;
        var own = BinaryPrimitives.ReadUInt64LittleEndian(key);
        var order = (own & ObjectMask).CompareTo(id & ObjectMask);
        return order != 0 ? order : (own >> 60).CompareTo(id >> 60);
    }

    /// <summary>A data stream along its extents, each looked up as the reading reaches it.</summary>
    private sealed class FileData(DiskImageApfs owner, ApfsVolume volume, ulong number, long size) : Stream
    {
        private long _position;
        private long _start; // the current extent: its place in the file, length and first block (0: a hole)
        private long _length;
        private long _block;

        private void FindExtent()
        {
            var id = number | (ulong)KindExtent << 60;
            var record = owner.Find(volume.Files, key =>
            {
                var order = Compare(key, id);
                return order != 0 ? order : key.Length < 16 ? -1 : BinaryPrimitives.ReadUInt64LittleEndian(key[8..]).CompareTo((ulong)_position);
            });
            if (record is not { KeyLength: >= 16, ValueLength: >= 16 } r || Compare(r.KeySpan, id) != 0)
                throw owner.Damaged("a file's extents end before its size");
            _start = BinaryPrimitives.ReadInt64LittleEndian(r.KeySpan[8..]);
            _length = (long)(BinaryPrimitives.ReadUInt64LittleEndian(r.ValueSpan) & 0x00FF_FFFF_FFFF_FFFF);
            _block = BinaryPrimitives.ReadInt64LittleEndian(r.ValueSpan[8..]);
            if (_position - _start >= _length)
                throw owner.Damaged("a file's extents end before its size");
            if (_block != 0 && (_block < 0 || _block >= owner._blocks || (_length + owner._blockSize - 1) / owner._blockSize > owner._blocks - _block))
                throw owner.Damaged("an extent lies outside the volume");
        }

        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => size;

        public override long Position
        {
            get => _position;
            set => _position = value >= 0 ? value : throw new ArgumentOutOfRangeException(nameof(value));
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            var left = size - _position;
            if (buffer.Length == 0 || left <= 0)
                return 0;
            if (_position < _start || _position - _start >= _length)
                FindExtent();
            var within = _position - _start;
            var take = (int)Math.Min(Math.Min(buffer.Length, left), _length - within);
            if (_block == 0)
            {
                buffer[..take].Clear();
            }
            else
            {
                var at = _block * owner._blockSize + within;
                if (at > owner._volume.Length - take)
                    throw owner.Damaged("a block lies beyond the end of the image");
                owner._volume.Position = at;
                owner._volume.ReadExactly(buffer[..take]);
            }
            _position += take;
            return take;
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
