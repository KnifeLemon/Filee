// Reads HFS+ and HFSX volumes (Mac disk images, external drives), written from Apple's Technical Note TN1150, "HFS Plus
// Volume Format", and for extended attributes from the published kernel header (hfs/hfs_format.h). Only what reading
// the files needs; the journal is not replayed. Everything is big endian.
//
//   Volume header (512 bytes at byte 1024): "H+" or "HX", attributes u32 at 4 (bit 13: journaled), block size u32 at
//     40, blocks u32 at 44, then forks of 80 bytes: extents overflow file at 192, catalog at 272, attributes at 352.
//   Fork: size u64 at 0, blocks u32 at 12, eight extents (first block u32, block count u32) from 16; further ones lie
//     in the extents overflow file, eight at a time.
//   B-tree: nodes of one size; the first is the header: after the 14-byte node descriptor its root u32 at 2, first and
//     last leaf u32 at 10 and 14, node size u16 at 18, node count u32 at 22. Node descriptor: next node u32 at 0, kind
//     i8 at 8 (-1 leaf, 0 index, 1 header), height at 9, record count u16 at 10; the records' offsets u16 lie at the
//     node's end, last first. A record is a key (length u16 first) and its data, an index record's the child node u32.
//   Catalog: key parent folder u32 at 2, name length u16 at 6, UTF-16 from 8. Record: kind u16 (1 folder, 2 file, 3 and
//     4 threads, which only lead from a number to its name), number u32 at 8, changed u32 at 16 (seconds since 1904,
//     UTC), owner flags at 41 (0x20 compressed), mode u16 at 42, hard link number u32 at 44, for files type and
//     creator at 48, data fork at 88 and resource fork at 168. The root folder is number 2, its name the volume's.
//   Extents overflow: key fork at 2 (0 data, 0xFF resource), file number u32 at 4, first block u32 at 8.
//   Attributes: key file number u32 at 4, first block u32 at 8, name length u16 at 12, UTF-16 from 14. Record: kind u32
//     (0x10 inline: size u32 at 12, data from 16; 0x20: a fork at 8).
//
// The catalog's leaves are read once in order, so folders come from each record's parent and neither index nodes nor
// the order of names (which HFSX may tell apart by case) matter. Hard links are files of type "hlnk" whose content is
// "iNode<number>" in a hidden folder of the root; folder links (Time Machine) are "fdrp" ones that lead to
// "dir_<number>" in another. Both are followed there and nowhere else, and neither folder is unpacked. Symbolic links
// and devices are left out. Files macOS keeps compressed are read through DiskImageDecmpfs. Names are stored
// decomposed and are composed for the files written; resource forks are left out.
//
// Every offset, size and extent is checked against its node, fork and the volume, the trees against a size, the leaves
// against the number of nodes (a loop ends there), a search against the tree's height, folders against a depth and
// the folders they lie in. A folder no path from the root reaches (a loop, or a missing parent) is damage. A file's
// extents are read as the file is.

using System.Buffers.Binary;
using System.Text;

namespace Filee.Engines.Archives;

/// <summary>One HFS+ or HFSX volume, read in-process.</summary>
internal sealed class DiskImageHfsPlus
{
    private const int MaxDepth = 128;

    /// <summary>The most a B-tree may hold: a catalog of a million files takes some hundred megabytes.</summary>
    private const long MaxTreeBytes = 4L * 1024 * 1024 * 1024;

    private const int MaxTreeHeight = 16;
    private const int CachedNodes = 128;
    private const int DescriptorSize = 14;
    private const int ForkSize = 80;
    private const int FolderRecordSize = 88, FileRecordSize = 248;
    private const uint RootParent = 1, RootFolder = 2, ExtentsFile = 3, CatalogFile = 4, AttributesFile = 8;
    private const byte DataFork = 0, ResourceFork = 0xFF;

    private const string HardLinkFolder = "\0\0\0\0HFS+ Private Data", FolderLinkFolder = ".HFS+ Private Directory Data\r";

    private readonly Stream _volume;
    private readonly string _name;
    private readonly int _blockSize;
    private readonly uint _blocks;
    private readonly bool _journaled;
    private readonly Tree? _extents;
    private readonly Tree _catalog;
    private readonly Tree? _attributes;

    /// <summary>The volume's name, known after <see cref="Walk"/>.</summary>
    public string? Label { get; private set; }

    /// <summary>An HFS+ or HFSX volume header at byte 1024 of <paramref name="head"/>.</summary>
    public static bool Detect(ReadOnlySpan<byte> head) =>
        head.Length >= 1026 && head[1024] == 'H' && head[1025] is (byte)'+' or (byte)'X';

    public DiskImageHfsPlus(Stream volume, string archiveName)
    {
        _volume = volume;
        _name = archiveName;
        var header = DiskImagePartitions.ReadAt(volume, 1024, 512);
        if (header.Length < 512)
            throw Damaged("invalid volume header");
        var h = header.AsSpan();
        var blockSize = BinaryPrimitives.ReadUInt32BigEndian(h[40..]);
        _blocks = BinaryPrimitives.ReadUInt32BigEndian(h[44..]);
        if (blockSize is < 512 or > 1 << 20 || !uint.IsPow2(blockSize) || _blocks == 0)
            throw Damaged("invalid volume header");
        _blockSize = (int)blockSize;
        _journaled = (BinaryPrimitives.ReadUInt32BigEndian(h[4..]) & 1 << 13) != 0;
        _extents = OpenTree(h.Slice(192, ForkSize), ExtentsFile);
        _catalog = OpenTree(h.Slice(272, ForkSize), CatalogFile) ?? throw Damaged("the catalog is missing");
        _attributes = OpenTree(h.Slice(352, ForkSize), AttributesFile);
    }

    private Exception Damaged(string detail) => ArchiveSafety.Damaged(_name, detail);

    // ───────── Folders and files ─────────

    private enum Kind
    {
        File,
        Folder,
        HardLink,
        FolderLink,
        LeftOut,
    }

    /// <summary>One catalog record: what it is, its number (a hard link's: the one it leads to) and where the record lies.</summary>
    private sealed record Entry(string Name, Kind Kind, uint Number, bool Compressed, long Size, DateTime? Modified, uint Node, int Index);

    /// <summary>A folder being unpacked (or, without a path, only looked at) and the ones it lies in.</summary>
    private sealed record Level(uint Folder, string? Path, int Depth, Level? Up);

    /// <summary>
    /// The files and folders below the root, their paths under <paramref name="prefix"/> ("" for the top), counted
    /// against <paramref name="nodes"/>' limit.
    /// </summary>
    public void Walk(string prefix, List<DiskImageNode> nodes, NameTally names, CancellationToken cancellationToken)
    {
        var folders = ReadCatalog(names, cancellationToken);
        if (folders.GetValueOrDefault(RootParent)?.Find(e => e.Kind == Kind.Folder && e.Number == RootFolder) is not { } root)
            throw Damaged("the root folder is missing");
        Label = root.Name.Trim() is { Length: > 0 } label && !label.Any(char.IsControl) ? Compose(label) : null;

        var hardLinks = Linked(folders, HardLinkFolder);
        var folderLinks = Linked(folders, FolderLinkFolder);
        var visited = new HashSet<uint> { RootParent };
        var stack = new Stack<Level>();
        stack.Push(new Level(RootFolder, prefix, 0, null));
        while (stack.TryPop(out var at))
        {
            cancellationToken.ThrowIfCancellationRequested();
            visited.Add(at.Folder);
            foreach (var entry in folders.GetValueOrDefault(at.Folder) ?? [])
            {
                var hidden = at.Path is null || at.Folder == RootFolder && Hidden(entry);
                if (hidden && entry.Kind != Kind.Folder)
                    continue;
                var target = entry.Kind switch
                {
                    Kind.HardLink => hardLinks.GetValueOrDefault("iNode" + entry.Number) is { Kind: Kind.File } file ? file : null,
                    Kind.FolderLink => folderLinks.GetValueOrDefault("dir_" + entry.Number) is { Kind: Kind.Folder } folder ? folder : null,
                    _ => entry,
                } ?? throw Damaged("a hard link leads to nothing");
                var path = hidden ? null : at.Path!.Length == 0 ? FileName(entry.Name) : at.Path + "/" + FileName(entry.Name);
                if (path is not null)
                {
                    if (nodes.Count >= ArchiveSafety.EntryLimit)
                        throw ArchiveSafety.TooManyEntries(_name);
                    names.Add(path);
                    nodes.Add(target.Kind switch
                    {
                        Kind.LeftOut => new DiskImageNode(path, false, true, 0, target.Modified, null),
                        Kind.Folder => new DiskImageNode(path, true, false, 0, target.Modified, null),
                        _ => new DiskImageNode(path, false, false, target.Size, target.Modified, () => Open(target)),
                    });
                }
                if (target.Kind != Kind.Folder)
                    continue;
                if (at.Depth >= MaxDepth)
                    throw Damaged("the folders are nested too deeply");
                for (var up = at; up is not null; up = up.Up)
                {
                    if (up.Folder == target.Number)
                        throw Damaged("its folders form a loop");
                }
                stack.Push(new Level(target.Number, path, at.Depth + 1, at));
            }
        }
        if (folders.Keys.Any(f => !visited.Contains(f)))
            throw Damaged("some of its folders form a loop or lie in no folder");
    }

    /// <summary>What lies in one of the root's hidden folders, by name.</summary>
    private static Dictionary<string, Entry> Linked(Dictionary<uint, List<Entry>> folders, string folder)
    {
        var found = new Dictionary<string, Entry>(StringComparer.Ordinal);
        if (folders.GetValueOrDefault(RootFolder)?.Find(e => e.Kind == Kind.Folder && e.Name == folder) is { } hidden)
        {
            foreach (var entry in folders.GetValueOrDefault(hidden.Number) ?? [])
                found[entry.Name] = entry;
        }
        return found;
    }

    /// <summary>What macOS never shows at the top: where hard links lead, and the journal.</summary>
    private bool Hidden(Entry entry) =>
        entry.Name is HardLinkFolder or FolderLinkFolder || _journaled && entry.Name is ".journal" or ".journal_info_block";

    private static string FileName(string name) => Compose(name.Replace('/', '_').Replace('\0', '_'));

    private static string Compose(string name)
    {
        try
        {
            return name.Normalize(NormalizationForm.FormC);
        }
        catch (ArgumentException)
        {
            return name; // half a surrogate pair: as it is
        }
    }

    /// <summary>Every file and folder by the folder it lies in, from the catalog's leaves in order.</summary>
    private Dictionary<uint, List<Entry>> ReadCatalog(NameTally names, CancellationToken cancellationToken)
    {
        var folders = new Dictionary<uint, List<Entry>>();
        var (count, read, last) = (0, 0u, 0u);
        for (var number = _catalog.FirstLeaf; number != 0;)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (++read > _catalog.Nodes)
                throw Damaged("its catalog forms a loop");
            var node = _catalog.Read(number);
            if (node.Kind != Node.Leaf)
                throw Damaged("the catalog's leaves are broken");
            for (var i = 0; i < node.Count; i++)
            {
                if (ReadEntry(node, number, i) is not var (parent, entry))
                    continue;
                if (++count > ArchiveSafety.EntryLimit)
                    throw ArchiveSafety.TooManyEntries(_name);
                names.Add(entry.Name);
                if (!folders.TryGetValue(parent, out var list))
                    folders[parent] = list = [];
                list.Add(entry);
            }
            last = number;
            number = node.Next;
        }
        if (last != _catalog.LastLeaf)
            throw Damaged("the catalog's leaves are broken");
        return folders;
    }

    /// <summary>A file or folder record, or null for the others.</summary>
    private (uint Parent, Entry Entry)? ReadEntry(Node node, uint number, int index)
    {
        var key = _catalog.Key(node, index);
        var data = _catalog.Data(node, index);
        var kind = data.Length < 2 ? 0 : BinaryPrimitives.ReadUInt16BigEndian(data);
        if (kind is 3 or 4)
            return null;
        int length = key.Length < 8 ? 0 : BinaryPrimitives.ReadUInt16BigEndian(key[6..]);
        if (kind is not (1 or 2) || length is 0 or > 255 || 8 + length * 2 > key.Length
            || data.Length < (kind == 1 ? FolderRecordSize : FileRecordSize))
            throw Damaged("a catalog record is out of bounds");
        var parent = BinaryPrimitives.ReadUInt32BigEndian(key[2..]);
        var name = Encoding.BigEndianUnicode.GetString(key.Slice(8, length * 2));
        var id = BinaryPrimitives.ReadUInt32BigEndian(data[8..]);
        var modified = Time(BinaryPrimitives.ReadUInt32BigEndian(data[16..]));
        Entry Of(Kind what, uint to, long size = 0, bool compressed = false) => new(name, what, to, compressed, size, modified, number, index);
        if (kind == 1)
            return (parent, Of(Kind.Folder, id));

        var mode = BinaryPrimitives.ReadUInt16BigEndian(data[42..]) & 0xF000;
        var type = data.Slice(48, 8);
        var link = BinaryPrimitives.ReadUInt32BigEndian(data[44..]);
        if (mode is not (0 or 0x8000) || type.SequenceEqual("slnkrhap"u8))
            return (parent, Of(Kind.LeftOut, id)); // links, devices and the like
        if (type.SequenceEqual("hlnkhfs+"u8))
            return (parent, Of(Kind.HardLink, link));
        // The Finder's aliases have the same type; a folder link is part of a chain of links.
        if (type.SequenceEqual("fdrpMACS"u8) && (data[3] & 0x20) != 0)
            return (parent, Of(Kind.FolderLink, link));
        var size = Fork(data.Slice(88, ForkSize), id, DataFork).Size;
        if ((data[41] & 0x20) == 0 || size != 0)
            return (parent, Of(Kind.File, id, size));
        return (parent, Of(Kind.File, id, DiskImageDecmpfs.SizeOf(CompressionHeader(id), _name), compressed: true));
    }

    private static DateTime? Time(uint seconds)
    {
        var time = new DateTime(1904, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(seconds).ToLocalTime();
        return time.Year < 1980 ? null : time;
    }

    /// <summary>The content of a file.</summary>
    private Stream Open(Entry file)
    {
        var data = _catalog.Data(_catalog.Read(file.Node), file.Index);
        if (!file.Compressed)
            return new ForkStream(this, Fork(data.Slice(88, ForkSize), file.Number, DataFork));
        var resources = Fork(data.Slice(168, ForkSize), file.Number, ResourceFork);
        return new DiskImageDecmpfs(CompressionHeader(file.Number), resources.Size == 0 ? null : new ForkStream(this, resources), _name);
    }

    // ───────── Extended attributes ─────────

    /// <summary>The attribute that says how macOS compressed a file.</summary>
    private byte[] CompressionHeader(uint file)
    {
        if (_attributes?.Find(key => key.Length < 14 ? -1 : CompareAttribute(key, file, DiskImageDecmpfs.AttributeName)) is not { } record)
            throw Damaged("a compressed file's header is missing");
        var data = record.Span;
        var kind = data.Length < 16 ? 0 : BinaryPrimitives.ReadUInt32BigEndian(data);
        if (kind == 0x10 && BinaryPrimitives.ReadUInt32BigEndian(data[12..]) <= data.Length - 16)
            return data.Slice(16, (int)BinaryPrimitives.ReadUInt32BigEndian(data[12..])).ToArray();
        if (kind != 0x20 || data.Length < 8 + ForkSize)
            throw Damaged("an extended attribute is out of bounds");
        // Its further extents, if any, would be records of their own; a header is far too small to need them.
        var fork = Fork(data.Slice(8, ForkSize), AttributesFile, DataFork);
        if (fork.Size > DiskImageDecmpfs.MaxAttribute)
            throw Damaged("an extended attribute is out of bounds");
        var bytes = new byte[fork.Size];
        using var stream = new ForkStream(this, fork, overflow: false);
        stream.ReadExactly(bytes);
        return bytes;
    }

    /// <summary>How a key of the attributes file compares with the first record of an attribute.</summary>
    private static int CompareAttribute(ReadOnlySpan<byte> key, uint file, string name)
    {
        var order = BinaryPrimitives.ReadUInt32BigEndian(key[4..]).CompareTo(file);
        if (order != 0)
            return order;
        var length = Math.Min(BinaryPrimitives.ReadUInt16BigEndian(key[12..]), (key.Length - 14) / 2);
        for (var i = 0; i < Math.Min(length, name.Length); i++)
        {
            order = BinaryPrimitives.ReadUInt16BigEndian(key[(14 + i * 2)..]).CompareTo(name[i]);
            if (order != 0)
                return order;
        }
        order = length.CompareTo(name.Length);
        return order != 0 ? order : BinaryPrimitives.ReadUInt32BigEndian(key[8..]).CompareTo(0u);
    }

    // ───────── Forks ─────────

    /// <summary>The size, place and first extents of a fork.</summary>
    private sealed record ForkInfo(uint File, byte Kind, long Size, byte[] Extents);

    private ForkInfo Fork(ReadOnlySpan<byte> fork, uint file, byte kind)
    {
        var size = BinaryPrimitives.ReadInt64BigEndian(fork);
        long blocks = BinaryPrimitives.ReadUInt32BigEndian(fork[12..]);
        if (size < 0 || blocks > _blocks || size > blocks * _blockSize)
            throw Damaged("a file's size is out of bounds");
        return new ForkInfo(file, kind, size, fork.Slice(16, 64).ToArray());
    }

    /// <summary>A fork's data along its extents, which are looked up as the reading reaches them.</summary>
    private sealed class ForkStream : Stream
    {
        private readonly DiskImageHfsPlus _owner;
        private readonly ForkInfo _fork;
        private readonly bool _overflow;
        private readonly List<(long First, long Start, long Count)> _runs = [];
        private long _mapped;
        private long _position;
        private int _last;

        /// <param name="overflow">Whether further extents may lie in the extents overflow file (not that file's own).</param>
        public ForkStream(DiskImageHfsPlus owner, ForkInfo fork, bool overflow = true)
        {
            _owner = owner;
            _fork = fork;
            _overflow = overflow;
            Add(fork.Extents);
        }

        /// <summary>Adds up to eight extents; false when there was none.</summary>
        private bool Add(ReadOnlySpan<byte> extents)
        {
            var before = _mapped;
            for (var i = 0; i < 8; i++)
            {
                long start = BinaryPrimitives.ReadUInt32BigEndian(extents[(i * 8)..]);
                long count = BinaryPrimitives.ReadUInt32BigEndian(extents[(i * 8 + 4)..]);
                if (count == 0)
                    break;
                if (start > _owner._blocks - count)
                    throw _owner.Damaged("an extent lies outside the volume");
                _runs.Add((_mapped, start, count));
                _mapped += count;
            }
            return _mapped > before;
        }

        private (long First, long Start, long Count) Run(long block)
        {
            while (block >= _mapped)
            {
                var mapped = (uint)_mapped; // a fork has fewer blocks than the volume, so this never overflows
                if (!_overflow || _owner._extents?.Find(key => key.Length < 12 ? -1 : Compare(key, _fork, mapped)) is not { Length: >= 64 } record
                    || !Add(record.Span))
                    throw _owner.Damaged("a file's blocks end before its size");
            }
            for (var i = _last; i < Math.Min(_last + 2, _runs.Count); i++)
            {
                if (block >= _runs[i].First && block < _runs[i].First + _runs[i].Count)
                    return _runs[_last = i]; // mostly the same extent or the next one
            }
            var (low, high) = (0, _runs.Count - 1);
            while (low < high)
            {
                var middle = (low + high + 1) / 2;
                if (_runs[middle].First <= block)
                    low = middle;
                else
                    high = middle - 1;
            }
            return _runs[_last = low];
        }

        private static int Compare(ReadOnlySpan<byte> key, ForkInfo fork, uint block)
        {
            var order = BinaryPrimitives.ReadUInt32BigEndian(key[4..]).CompareTo(fork.File);
            if (order == 0)
                order = key[2].CompareTo(fork.Kind);
            return order != 0 ? order : BinaryPrimitives.ReadUInt32BigEndian(key[8..]).CompareTo(block);
        }

        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => _fork.Size;

        public override long Position
        {
            get => _position;
            set => _position = value >= 0 ? value : throw new ArgumentOutOfRangeException(nameof(value));
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            var left = _fork.Size - _position;
            if (buffer.Length == 0 || left <= 0)
                return 0;
            var run = Run(_position / _owner._blockSize);
            var within = _position - run.First * _owner._blockSize;
            var take = (int)Math.Min(Math.Min(buffer.Length, left), run.Count * _owner._blockSize - within);
            var at = run.Start * _owner._blockSize + within;
            if (at + take > _owner._volume.Length)
                throw _owner.Damaged("a block lies beyond the end of the image");
            _owner._volume.Position = at;
            _owner._volume.ReadExactly(buffer[..take]);
            _position += take;
            return take;
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    // ───────── B-trees ─────────

    /// <summary>One node: its bytes and what its descriptor says.</summary>
    private sealed record Node(byte[] Bytes)
    {
        public const int Leaf = -1, Index = 0, Header = 1;

        public uint Next => BinaryPrimitives.ReadUInt32BigEndian(Bytes);
        public int Kind => (sbyte)Bytes[8];
        public int Height => Bytes[9];
        public int Count => BinaryPrimitives.ReadUInt16BigEndian(Bytes.AsSpan(10));
    }

    /// <summary>How a key (with its length) compares with the one looked for.</summary>
    private delegate int KeyOrder(ReadOnlySpan<byte> key);

    private Tree? OpenTree(ReadOnlySpan<byte> fork, uint file)
    {
        var info = Fork(fork, file, DataFork);
        return info.Size == 0 ? null : new Tree(this, info);
    }

    private sealed class Tree
    {
        private readonly DiskImageHfsPlus _owner;
        private readonly ForkStream _file;
        private readonly int _nodeSize;
        private readonly uint _root;
        private readonly Dictionary<uint, Node> _cache = [];

        public uint Nodes { get; }
        public uint FirstLeaf { get; }
        public uint LastLeaf { get; }

        public Tree(DiskImageHfsPlus owner, ForkInfo fork)
        {
            _owner = owner;
            _file = new ForkStream(owner, fork, overflow: fork.File != ExtentsFile);
            if (fork.Size > MaxTreeBytes)
                throw ArchiveSafety.Oversized(owner._name, $"its catalog is larger than {ArchiveSafety.FormatSize(MaxTreeBytes)}");
            if (fork.Size < 512)
                throw owner.Damaged("a catalog header is invalid");
            var head = new byte[512];
            _file.ReadExactly(head);
            var record = head.AsSpan(DescriptorSize);
            _root = BinaryPrimitives.ReadUInt32BigEndian(record[2..]);
            FirstLeaf = BinaryPrimitives.ReadUInt32BigEndian(record[10..]);
            LastLeaf = BinaryPrimitives.ReadUInt32BigEndian(record[14..]);
            _nodeSize = BinaryPrimitives.ReadUInt16BigEndian(record[18..]);
            if (new Node(head).Kind != Node.Header || _nodeSize < 512 || !int.IsPow2(_nodeSize))
                throw owner.Damaged("a catalog header is invalid");
            Nodes = (uint)Math.Min(BinaryPrimitives.ReadUInt32BigEndian(record[22..]), fork.Size / _nodeSize);
        }

        /// <summary>Node <paramref name="number"/>, from a small cache.</summary>
        public Node Read(uint number)
        {
            if (_cache.TryGetValue(number, out var known))
                return known;
            if (number == 0 || number >= Nodes)
                throw _owner.Damaged("a catalog node lies outside its file");
            var bytes = new byte[_nodeSize];
            _file.Position = (long)number * _nodeSize;
            _file.ReadExactly(bytes);
            var node = new Node(bytes);
            if (DescriptorSize + (node.Count + 1) * 2 > _nodeSize)
                throw _owner.Damaged("a catalog node is out of bounds");
            if (_cache.Count >= CachedNodes)
                _cache.Clear();
            return _cache[number] = node;
        }

        /// <summary>The key of a node's record, its length included.</summary>
        public ReadOnlySpan<byte> Key(Node node, int index)
        {
            var (start, key, _) = Bounds(node, index);
            return node.Bytes.AsSpan(start, key);
        }

        /// <summary>What a node's record holds behind its key.</summary>
        public ReadOnlySpan<byte> Data(Node node, int index)
        {
            var (start, key, end) = Bounds(node, index);
            return node.Bytes.AsSpan((start + key)..end);
        }

        private (int Start, int KeyLength, int End) Bounds(Node node, int index)
        {
            var bytes = node.Bytes.AsSpan();
            int start = BinaryPrimitives.ReadUInt16BigEndian(bytes[(_nodeSize - 2 * (index + 1))..]);
            int end = BinaryPrimitives.ReadUInt16BigEndian(bytes[(_nodeSize - 2 * (index + 2))..]);
            if (start < DescriptorSize || end < start + 2 || end > _nodeSize - 2 * (node.Count + 1))
                throw _owner.Damaged("a catalog record is out of bounds");
            var key = (2 + BinaryPrimitives.ReadUInt16BigEndian(bytes[start..]) + 1) & ~1;
            if (key > end - start)
                throw _owner.Damaged("a catalog record is out of bounds");
            return (start, key, end);
        }

        /// <summary>What the record holds whose key <paramref name="compare"/> calls equal (0), looked for from the root down; null when there is none.</summary>
        public ReadOnlyMemory<byte>? Find(KeyOrder compare)
        {
            var number = _root;
            var height = 0;
            for (var level = 0; number != 0; level++)
            {
                var node = Read(number);
                if (level >= MaxTreeHeight || level > 0 && node.Height != height - 1
                    || node.Kind != (node.Height == 1 ? Node.Leaf : Node.Index))
                    throw _owner.Damaged("a catalog's index is broken");
                height = node.Height;
                // The last record not after the key.
                var (low, high, found, order) = (0, node.Count - 1, -1, -1);
                while (low <= high)
                {
                    var middle = (low + high) / 2;
                    var o = compare(Key(node, middle));
                    if (o > 0)
                        high = middle - 1;
                    else
                        (found, order, low) = (middle, o, middle + 1);
                }
                if (found < 0)
                    return null;
                var (start, key, end) = Bounds(node, found);
                if (node.Kind == Node.Leaf)
                    return order == 0 ? node.Bytes.AsMemory((start + key)..end) : null;
                if (end - start - key < 4)
                    throw _owner.Damaged("a catalog's index is broken");
                number = BinaryPrimitives.ReadUInt32BigEndian(node.Bytes.AsSpan(start + key));
            }
            return null;
        }
    }
}
