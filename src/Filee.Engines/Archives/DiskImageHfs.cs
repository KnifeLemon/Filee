// Reads HFS volumes (Mac floppies, CDs and disks before HFS+), written from Inside Macintosh: Files, "Data Organization
// on Volumes". Only what reading the files needs. Everything is big endian.
//
//   Master directory block (at byte 1024): "BD", blocks u16 at 18, block size u32 at 20, the 512-byte sector block 0
//     starts at u16 at 28, name (length u8, 27 bytes) at 36, then for the extents overflow file its size u32 at 130 and
//     three extents at 134, for the catalog the same at 146 and 150. An extent is a first block and a count, u16 each.
//     A volume that only wraps an HFS+ one has "H+" at 124 and the extent that holds it at 126.
//   B-tree: nodes of 512 bytes; the first is the header: after the 14-byte node descriptor the first and last leaf u32
//     at 10 and 14, node size u16 at 18, node count u32 at 22. Node descriptor: next node u32 at 0, kind i8 at 8 (-1
//     leaf, 1 header), record count u16 at 10; the records' offsets u16 lie at the node's end, last first. A record is
//     a key (length u8 first, filled to an even place) and its data.
//   Catalog: key parent folder u32 at 2, name (length u8 at 6, up to 31 bytes in Mac OS Roman). Record: kind u8 (1
//     folder, 2 file, 3 and 4 threads, which only lead from a number to its name). Folder: number u32 at 6, changed u32
//     at 14. File: number u32 at 20, data size u32 at 26, changed u32 at 48, three data extents at 74. Times are
//     seconds since 1904 in the Mac's local time. The root folder is number 2, its name the volume's.
//   Extents overflow: key fork u8 at 1 (0 data, 0xFF resource), file number u32 at 2, first block u16 at 6; three extents.
//
// The leaves of both trees are read once in order. Resource forks are left out, as from HFS+. Every offset, size and
// extent is checked against its node and the volume, the trees against a size and the leaves against the number of nodes
// (a loop ends there), folders against a depth; a folder no path from the root reaches is damage.

using System.Buffers.Binary;
using System.Text;

namespace Filee.Engines.Archives;

/// <summary>One HFS volume, read in-process.</summary>
internal sealed class DiskImageHfs
{
    private const int MaxDepth = 128;
    private const int NodeSize = 512;
    private const int DescriptorSize = 14;
    private const int FolderRecordSize = 70, FileRecordSize = 102, ExtentsSize = 12;
    private const uint RootParent = 1, RootFolder = 2, ExtentsFile = 3, CatalogFile = 4;

    /// <summary>The most a B-tree may hold: a volume has 65,535 blocks at most, so real ones stay far below.</summary>
    private const long MaxTreeBytes = 512L * 1024 * 1024;

    private static readonly Encoding MacRoman = CreateMacRoman();

    private readonly Stream _volume;
    private readonly string _name;
    private readonly long _start;
    private readonly long _blockSize;
    private readonly int _blocks;
    private readonly byte[] _header;
    private readonly Dictionary<(uint File, int Block), byte[]> _overflow = [];

    /// <summary>The volume's name.</summary>
    public string? Label { get; }

    /// <summary>An HFS volume at byte 1024 of <paramref name="head"/>.</summary>
    public static bool Detect(ReadOnlySpan<byte> head) => head.Length >= 1024 + 162 && head[1024] == 'B' && head[1025] == 'D';

    /// <summary>Where the HFS+ volume lies that an HFS one wraps (as Mac OS 8 made them), or null.</summary>
    public static (long Offset, long Length)? Wrapped(ReadOnlySpan<byte> head)
    {
        var block = head[1024..];
        if (!block.Slice(124, 2).SequenceEqual("H+"u8))
            return null;
        long size = BinaryPrimitives.ReadUInt32BigEndian(block[20..]);
        return (BinaryPrimitives.ReadUInt16BigEndian(block[28..]) * 512L + BinaryPrimitives.ReadUInt16BigEndian(block[126..]) * size,
            BinaryPrimitives.ReadUInt16BigEndian(block[128..]) * size);
    }

    public DiskImageHfs(Stream volume, string archiveName)
    {
        _volume = volume;
        _name = archiveName;
        _header = DiskImagePartitions.ReadAt(volume, 1024, 162);
        if (_header.Length < 162)
            throw Damaged("invalid volume header");
        _blocks = BinaryPrimitives.ReadUInt16BigEndian(_header.AsSpan(18));
        _blockSize = BinaryPrimitives.ReadUInt32BigEndian(_header.AsSpan(20));
        _start = BinaryPrimitives.ReadUInt16BigEndian(_header.AsSpan(28)) * 512L;
        if (_blocks == 0 || _blockSize < 512 || _blockSize % 512 != 0)
            throw Damaged("invalid volume header");
        Label = MacRoman.GetString(_header.AsSpan(37, Math.Min(27, (int)_header[36]))).Trim() is { Length: > 0 } label && !label.Any(char.IsControl) ? label : null;
    }

    private Exception Damaged(string detail) => ArchiveSafety.Damaged(_name, detail);

    private static Encoding CreateMacRoman()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(10000);
    }

    private sealed record Entry(string Name, bool IsFolder, uint Number, long Size, DateTime? Modified, byte[] Extents);

    /// <summary>
    /// The files and folders below the root, their paths under <paramref name="prefix"/> ("" for the top), counted
    /// against <paramref name="nodes"/>' limit.
    /// </summary>
    public void Walk(string prefix, List<DiskImageNode> nodes, NameTally names, CancellationToken cancellationToken)
    {
        foreach (var (key, data) in Leaves(ExtentsFile, 130, cancellationToken))
        {
            if (key.Length < 8 || data.Length < ExtentsSize)
                throw Damaged("an extents record is out of bounds");
            if (key.Span[1] == 0) // a data fork's
                _overflow[(BinaryPrimitives.ReadUInt32BigEndian(key.Span[2..]), BinaryPrimitives.ReadUInt16BigEndian(key.Span[6..]))] = data[..ExtentsSize].ToArray();
        }

        var folders = new Dictionary<uint, List<Entry>>();
        var count = 0;
        foreach (var (key, data) in Leaves(CatalogFile, 146, cancellationToken))
        {
            if (ReadEntry(key.Span, data.Span) is not var (parent, entry))
                continue;
            if (++count > ArchiveSafety.EntryLimit)
                throw ArchiveSafety.TooManyEntries(_name);
            if (!folders.TryGetValue(parent, out var list))
                folders[parent] = list = [];
            list.Add(entry);
        }
        if (folders.GetValueOrDefault(RootParent)?.Any(e => e.IsFolder && e.Number == RootFolder) != true)
            throw Damaged("the root folder is missing");

        var visited = new HashSet<uint> { RootParent, RootFolder };
        var stack = new Stack<(uint Folder, string Path, int Depth)>();
        stack.Push((RootFolder, prefix, 0));
        while (stack.TryPop(out var at))
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var entry in folders.GetValueOrDefault(at.Folder) ?? [])
            {
                if (nodes.Count >= ArchiveSafety.EntryLimit)
                    throw ArchiveSafety.TooManyEntries(_name);
                var name = entry.Name.Replace('/', '_').Replace('\0', '_');
                var path = at.Path.Length == 0 ? name : at.Path + "/" + name;
                names.Add(path);
                nodes.Add(entry.IsFolder
                    ? new DiskImageNode(path, true, false, 0, entry.Modified, null)
                    : new DiskImageNode(path, false, false, entry.Size, entry.Modified, () => Open(entry.Number, entry.Extents, entry.Size)));
                if (!entry.IsFolder)
                    continue;
                if (at.Depth >= MaxDepth)
                    throw Damaged("the folders are nested too deeply");
                if (!visited.Add(entry.Number))
                    throw Damaged("its folders form a loop");
                stack.Push((entry.Number, path, at.Depth + 1));
            }
        }
        if (folders.Keys.Any(f => !visited.Contains(f)))
            throw Damaged("some of its folders form a loop or lie in no folder");
    }

    /// <summary>A file or folder record, or null for the others.</summary>
    private (uint Parent, Entry Entry)? ReadEntry(ReadOnlySpan<byte> key, ReadOnlySpan<byte> data)
    {
        var kind = data.Length < 2 ? 0 : data[0];
        if (kind is 3 or 4)
            return null;
        var length = key.Length < 7 ? 0 : key[6];
        if (kind is not (1 or 2) || length is 0 or > 31 || 7 + length > key.Length || data.Length < (kind == 1 ? FolderRecordSize : FileRecordSize))
            throw Damaged("a catalog record is out of bounds");
        var parent = BinaryPrimitives.ReadUInt32BigEndian(key[2..]);
        var name = MacRoman.GetString(key.Slice(7, length));
        return kind == 1
            ? (parent, new Entry(name, true, BinaryPrimitives.ReadUInt32BigEndian(data[6..]), 0, Time(BinaryPrimitives.ReadUInt32BigEndian(data[14..])), []))
            : (parent, new Entry(name, false, BinaryPrimitives.ReadUInt32BigEndian(data[20..]), BinaryPrimitives.ReadUInt32BigEndian(data[26..]),
                Time(BinaryPrimitives.ReadUInt32BigEndian(data[48..])), data.Slice(74, ExtentsSize).ToArray()));
    }

    private static DateTime? Time(uint seconds)
    {
        var time = new DateTime(1904, 1, 1, 0, 0, 0, DateTimeKind.Local).AddSeconds(seconds);
        return time.Year < 1980 ? null : time;
    }

    // ───────── Forks ─────────

    /// <summary>A data fork: its extents from the record, then those in the extents overflow file.</summary>
    private RunStream Open(uint file, byte[] extents, long size)
    {
        var runs = new List<(long Position, long Length)>();
        var mapped = 0;
        for (var record = extents; ;)
        {
            var before = mapped;
            for (var i = 0; i < ExtentsSize; i += 4)
            {
                int start = BinaryPrimitives.ReadUInt16BigEndian(record.AsSpan(i));
                int count = BinaryPrimitives.ReadUInt16BigEndian(record.AsSpan(i + 2));
                if (count == 0)
                    break;
                if (start + count > _blocks)
                    throw Damaged("an extent lies outside the volume");
                runs.Add((_start + start * _blockSize, count * _blockSize));
                mapped += count;
            }
            if (mapped * _blockSize >= size)
                return new RunStream(this, runs, size);
            // A fork has fewer blocks than the volume, so this ends.
            if (mapped == before || mapped > _blocks || !_overflow.TryGetValue((file, mapped), out record!))
                throw Damaged("a file's blocks end before its size");
        }
    }

    private sealed class RunStream(DiskImageHfs owner, List<(long Position, long Length)> runs, long size) : ReadOnlyDecoderStream
    {
        private int _run;
        private long _within;
        private long _left = size;

        public override int Read(Span<byte> buffer)
        {
            if (buffer.IsEmpty || _left == 0)
                return 0;
            if (_within == runs[_run].Length)
                (_run, _within) = (_run + 1, 0);
            var take = (int)Math.Min(Math.Min(buffer.Length, _left), runs[_run].Length - _within);
            var at = runs[_run].Position + _within;
            if (at + take > owner._volume.Length)
                throw owner.Damaged("a block lies beyond the end of the image");
            owner._volume.Position = at;
            owner._volume.ReadExactly(buffer[..take]);
            _within += take;
            _left -= take;
            return take;
        }
    }

    // ───────── B-trees ─────────

    /// <summary>The records in the leaves of a tree, in order; <paramref name="at"/> is its size and extents in the volume's header.</summary>
    private IEnumerable<(ReadOnlyMemory<byte> Key, ReadOnlyMemory<byte> Data)> Leaves(uint file, int at, CancellationToken cancellationToken)
    {
        long size = BinaryPrimitives.ReadUInt32BigEndian(_header.AsSpan(at));
        if (size == 0 && file == ExtentsFile)
            yield break;
        if (size > MaxTreeBytes)
            throw ArchiveSafety.Oversized(_name, $"its catalog is larger than {ArchiveSafety.FormatSize(MaxTreeBytes)}");
        if (size < NodeSize || size > _volume.Length)
            throw Damaged("a catalog header is invalid");
        var tree = new byte[size];
        // The overflow file has all its own extents in the header; the catalog may have more in it, read before.
        Open(file, _header.AsSpan(at + 4, ExtentsSize).ToArray(), size).ReadExactly(tree);
        var count = (uint)Math.Min(BinaryPrimitives.ReadUInt32BigEndian(tree.AsSpan(DescriptorSize + 22)), size / NodeSize);
        if (tree[8] != 1 || BinaryPrimitives.ReadUInt16BigEndian(tree.AsSpan(DescriptorSize + 18)) != NodeSize)
            throw Damaged("a catalog header is invalid");
        var (read, last) = (0u, 0u);
        for (var number = BinaryPrimitives.ReadUInt32BigEndian(tree.AsSpan(DescriptorSize + 10)); number != 0;)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (number >= count)
                throw Damaged("a catalog node lies outside its file");
            if (++read > count)
                throw Damaged("its catalog forms a loop");
            var node = tree.AsMemory((int)(number * NodeSize), NodeSize);
            var records = BinaryPrimitives.ReadUInt16BigEndian(node.Span[10..]);
            if ((sbyte)node.Span[8] != -1 || DescriptorSize + (records + 1) * 2 > NodeSize)
                throw Damaged("the catalog's leaves are broken");
            for (var i = 0; i < records; i++)
            {
                int start = BinaryPrimitives.ReadUInt16BigEndian(node.Span[(NodeSize - 2 * (i + 1))..]);
                int end = BinaryPrimitives.ReadUInt16BigEndian(node.Span[(NodeSize - 2 * (i + 2))..]);
                if (start < DescriptorSize || end <= start || end > NodeSize - 2 * (records + 1))
                    throw Damaged("a catalog record is out of bounds");
                var key = node.Span[start] + 1;
                var data = start + (key + 1 & ~1);
                if (data > end)
                    throw Damaged("a catalog record is out of bounds");
                if (key > 1) // else a record deleted in place
                    yield return (node.Slice(start, key), node[data..end]);
            }
            last = number;
            number = BinaryPrimitives.ReadUInt32BigEndian(node.Span);
        }
        if (last != BinaryPrimitives.ReadUInt32BigEndian(tree.AsSpan(DescriptorSize + 14)))
            throw Damaged("the catalog's leaves are broken");
    }
}
