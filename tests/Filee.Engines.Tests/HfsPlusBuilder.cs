// Writes HFS+ and HFSX volumes in code for the disk image tests, from Apple's TN1150 and independently of
// DiskImageHfsPlus: volume header and its copy, allocation, extents overflow, catalog and attributes files (B-trees
// with index levels), files and trees in more pieces than a fork's eight extents, decomposed names, hard links, folder
// links, symbolic links, a journal, and files compressed the way macOS keeps them (DecmpfsBuilder). 7-Zip and
// DiscUtils, where present, read the same images (HfsPlusTests).

using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using static Filee.Engines.Tests.ArchiveBuilders;

namespace Filee.Engines.Tests;

/// <summary>How macOS packed a file.</summary>
public enum MacCompression
{
    None,
    Zlib,
    Lzvn,
    Lzfse,
    Stored,
}

/// <summary>How <see cref="HfsPlusBuilder.Build"/> writes a volume.</summary>
/// <param name="NodeSize">Of the catalog and attributes files.</param>
/// <param name="OverflowNodeSize">Of the extents overflow file: with 512 bytes it has index nodes sooner.</param>
/// <param name="CaseSensitive">HFSX, its names ordered by their code units.</param>
/// <param name="Fragment">Every block of a file apart from the next, so all but eight extents are in the overflow file.</param>
/// <param name="FragmentTrees">The same for the catalog.</param>
/// <param name="Links">A symbolic link, a device, a folder "links" with a link to <paramref name="Shared"/>, and a journal.</param>
/// <param name="Shared">More names of files or folders ("name/"): path, and the path of the entry it leads to.</param>
public sealed record HfsPlusOptions(int BlockSize = 4096, int NodeSize = 4096, int OverflowNodeSize = 4096, bool CaseSensitive = false, bool Fragment = false,
    bool FragmentTrees = false, bool Links = false, MacCompression Compression = MacCompression.None, string Label = "Filee HFS",
    (string Name, string Target)[]? Shared = null);

/// <summary>Where things lie in an image, for tests that damage one.</summary>
/// <param name="Catalog">The catalog's nodes (the trees in one piece): image offset of its first byte.</param>
/// <param name="Records">Path (folders with "/") → image offset of its catalog record's data.</param>
public sealed record HfsPlusLayout(int Catalog, int NodeSize, Dictionary<string, int> Records);

internal static class HfsPlusBuilder
{
    private readonly record struct Extent(uint Start, uint Count);

    public static byte[] Build(IReadOnlyList<TestEntry> entries, HfsPlusOptions? options = null, Action<byte[], HfsPlusLayout>? patch = null)
    {
        var o = options ?? new HfsPlusOptions();
        var bs = o.BlockSize;
        var image = new MemoryStream();
        var next = (uint)((1536 + bs - 1) / bs);
        var overflow = new List<(uint File, byte Kind, uint First, byte[] Extents)>();

        // Writes a fork and returns its 80 bytes; extents past the eighth go to the overflow file.
        byte[] Fork(ReadOnlySpan<byte> data, uint file, byte kind, bool fragment)
        {
            var fork = new byte[80];
            var count = (uint)((data.Length + bs - 1) / bs);
            var extents = new List<Extent>();
            for (var i = 0u; i < count;)
            {
                var length = fragment ? 1 + i % 2 : count;
                length = Math.Min(length, count - i);
                extents.Add(new Extent(next, length));
                var part = data.Slice((int)i * bs, (int)Math.Min(length * bs, data.Length - i * bs));
                image.Position = (long)next * bs;
                image.Write(part);
                next += length + (fragment ? 1u : 0);
                i += length;
            }
            image.SetLength((long)next * bs);
            BinaryPrimitives.WriteInt64BigEndian(fork, data.Length);
            BinaryPrimitives.WriteUInt32BigEndian(fork.AsSpan(12), count);
            var first = 0u;
            for (var i = 0; i < extents.Count; i += 8)
            {
                var group = new byte[64];
                var start = first;
                for (var n = 0; n < 8 && i + n < extents.Count; n++)
                {
                    BinaryPrimitives.WriteUInt32BigEndian(group.AsSpan(n * 8), extents[i + n].Start);
                    BinaryPrimitives.WriteUInt32BigEndian(group.AsSpan(n * 8 + 4), extents[i + n].Count);
                    first += extents[i + n].Count;
                }
                if (i == 0)
                    group.CopyTo(fork, 16);
                else
                    overflow.Add((file, kind, start, group));
            }
            return fork;
        }

        var id = 16u;
        var catalog = new List<(uint Parent, string Name, byte[] Data, string? Path)>();
        var attributes = new List<(uint File, byte[] Data)>();
        void Add(uint parent, string name, uint number, byte[] record, string? path)
        {
            name = name.Normalize(NormalizationForm.FormD);
            catalog.Add((parent, name, record, path));
            var thread = new byte[10 + name.Length * 2];
            thread[1] = (byte)(record[1] == 1 ? 3 : 4);
            BinaryPrimitives.WriteUInt32BigEndian(thread.AsSpan(4), parent);
            BinaryPrimitives.WriteUInt16BigEndian(thread.AsSpan(8), (ushort)name.Length);
            Encoding.BigEndianUnicode.GetBytes(name).CopyTo(thread, 10);
            catalog.Add((number, "", thread, null));
        }

        // ───── Folders and files ─────
        var folders = new Dictionary<string, uint> { [""] = 2 };
        uint Folder(string path)
        {
            if (folders.TryGetValue(path, out var known))
                return known;
            var parent = Folder(path.Contains('/') ? path[..path.LastIndexOf('/')] : "");
            var number = folders[path] = id++;
            var time = entries.FirstOrDefault(e => e.IsFolder && e.Name.TrimEnd('/') == path)?.Time ?? KnownTime;
            Add(parent, path[(path.LastIndexOf('/') + 1)..], number, FolderRecord(number, time), path + "/");
            return number;
        }
        (uint Parent, string Name) Place(string path) =>
            (Folder(path.Contains('/') ? path[..path.LastIndexOf('/')] : ""), path[(path.LastIndexOf('/') + 1)..]);

        var shared = o.Shared ?? [];
        var targets = shared.Select(s => s.Target).ToHashSet();
        uint hidden = 0, hiddenFolders = 0;
        if (shared.Length > 0)
        {
            hidden = id++;
            Add(2, "\0\0\0\0HFS+ Private Data", hidden, FolderRecord(hidden, KnownTime), null);
            hiddenFolders = id++;
            Add(2, ".HFS+ Private Directory Data\r", hiddenFolders, FolderRecord(hiddenFolders, KnownTime), null);
        }
        var linked = new Dictionary<string, uint>();
        foreach (var target in targets.Where(t => t.EndsWith('/')))
        {
            // The folder itself lies in the hidden one; its place in the tree becomes a link.
            var number = linked[target] = folders[target.TrimEnd('/')] = id++;
            Add(hiddenFolders, "dir_" + number, number, FolderRecord(number, KnownTime), null);
        }
        foreach (var entry in entries)
        {
            var path = entry.Name.TrimEnd('/');
            if (entry.IsFolder)
            {
                Folder(path);
                continue;
            }
            var number = id++;
            var record = new byte[248];
            if (o.Compression == MacCompression.None || entry.Data!.Length == 0)
            {
                Fork(entry.Data, number, 0, o.Fragment).CopyTo(record, 88);
            }
            else
            {
                var (packed, resources) = DecmpfsBuilder.Pack(entry.Data, o.Compression);
                attributes.Add((number, packed));
                record[41] = 0x20;
                if (resources is not null)
                    Fork(resources, number, 0xFF, o.Fragment).CopyTo(record, 168);
            }
            FileRecord(record, number, entry.Time, 0x81A4);
            if (targets.Contains(path))
            {
                linked[path] = number;
                Add(hidden, "iNode" + number, number, record, null);
                continue;
            }
            var (parent, name) = Place(path);
            Add(parent, name, number, record, path);
        }
        foreach (var (name, target) in shared.Concat(targets.Select(t => (t, t))))
        {
            var (parent, leaf) = Place(name.TrimEnd('/'));
            var number = id++;
            var record = new byte[248];
            // A link's own time is the volume's, not its file's.
            FileRecord(record, number, KnownTime.AddYears(-3), 0x81A4, target.EndsWith('/') ? "fdrpMACS" : "hlnkhfs+", linked[target]);
            record[3] = 0x22; // has a thread, is part of a chain of links
            Add(parent, leaf, number, record, name);
        }
        if (o.Links)
        {
            var link = new byte[248];
            Fork("../../etc/hosts"u8, id, 0, false).CopyTo(link, 88);
            FileRecord(link, id, KnownTime, 0xA1FF, "slnkrhap");
            Add(2, "link", id++, link, "link");
            var device = new byte[248];
            FileRecord(device, id, KnownTime, 0x21A4, special: 0x03000002);
            Add(2, "null", id++, device, "null");
            foreach (var name in new[] { ".journal", ".journal_info_block" })
            {
                var journal = new byte[248];
                Fork(Noise(3000, 8), id, 0, false).CopyTo(journal, 88);
                FileRecord(journal, id, KnownTime, 0x8124);
                Add(2, name, id++, journal, name);
            }
        }
        Add(1, o.Label, 2, FolderRecord(2, KnownTime), "/");

        // ───── The trees ─────
        int Order(string a, string b) => o.CaseSensitive ? string.CompareOrdinal(a, b) : string.CompareOrdinal(a.ToLowerInvariant(), b.ToLowerInvariant());
        catalog.Sort((a, b) => a.Parent != b.Parent ? a.Parent.CompareTo(b.Parent) : Order(a.Name, b.Name));
        var catalogTree = Tree([.. catalog.Select(c => (CatalogKey(c.Parent, c.Name), c.Data))], o.NodeSize, 516, o.CaseSensitive ? (byte)0xBC : (byte)0xCF, 6, out var places);
        var attributesTree = Tree([.. attributes.OrderBy(a => a.File).Select(a => (AttributeKey(a.File), InlineAttribute(a.Data)))], o.NodeSize, 266, 0, 6, out _);
        var header = new byte[512];
        var catalogStart = next * (uint)bs;
        var catalogFork = Fork(catalogTree, 4, 0, o.FragmentTrees);
        catalogFork.CopyTo(header, 272);
        if (attributes.Count > 0 || !o.CaseSensitive) // a volume may have none, or an empty one
            Fork(attributesTree, 8, 0, false).CopyTo(header, 352);
        overflow.Sort((a, b) => (a.File, a.Kind, a.First).CompareTo((b.File, b.Kind, b.First)));
        Fork(Tree([.. overflow.Select(e => (ExtentsKey(e.File, e.Kind, e.First), e.Extents))], o.OverflowNodeSize, 10, 0, 2, out _), 3, 0, false).CopyTo(header, 192);
        var total = next + 1 + (next + 64) / 8 / (uint)bs + 1;
        var used = new byte[(total + 7) / 8];
        used.AsSpan().Fill(0xFF);
        Fork(used, 6, 0, false).CopyTo(header, 112);

        // ───── The volume header, and its copy 1024 bytes before the end ─────
        total = Math.Max(next + 1, total);
        image.SetLength((long)total * bs);
        "H+"u8.CopyTo(header);
        if (o.CaseSensitive)
            header[1] = (byte)'X';
        header[3] = (byte)(o.CaseSensitive ? 5 : 4);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4), o.Links ? 0x2100u : 0x100u);
        "10.0"u8.CopyTo(header.AsSpan(8));
        foreach (var at in (ReadOnlySpan<int>)[16, 20, 28])
            BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(at), Stamp(KnownTime));
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(32), entries.Count(e => !e.IsFolder));
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(36), folders.Count - 1);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(40), bs);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(44), total);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(48), total - next);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(64), id);
        header[79] = 1;
        image.Position = 1024;
        image.Write(header);
        image.Position = image.Length - 1024;
        image.Write(header);
        var bytes = image.ToArray();
        patch?.Invoke(bytes, new HfsPlusLayout((int)catalogStart, o.NodeSize,
            catalog.Select((c, i) => (c.Path, Offset: (int)catalogStart + places[i])).Where(p => p.Path is not null).ToDictionary(p => p.Path!, p => p.Offset)));
        return bytes;
    }

    // ───────────────────────── Records ─────────────────────────

    private static uint Stamp(DateTime time) => (uint)(time.ToUniversalTime() - new DateTime(1904, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;

    private static void Times(Span<byte> record, DateTime time)
    {
        // The changed time is the entry's, the others differ from it.
        BinaryPrimitives.WriteUInt32BigEndian(record[12..], Stamp(time) - 86400);
        BinaryPrimitives.WriteUInt32BigEndian(record[16..], Stamp(time));
        BinaryPrimitives.WriteUInt32BigEndian(record[20..], Stamp(time) + 86400);
        BinaryPrimitives.WriteUInt32BigEndian(record[24..], Stamp(time) + 86400);
    }

    private static byte[] FolderRecord(uint number, DateTime time)
    {
        var record = new byte[88];
        record[1] = 1;
        BinaryPrimitives.WriteUInt32BigEndian(record.AsSpan(8), number);
        Times(record, time);
        BinaryPrimitives.WriteUInt16BigEndian(record.AsSpan(42), 0x41ED);
        return record;
    }

    private static void FileRecord(byte[] record, uint number, DateTime time, ushort mode, string type = "", uint special = 1)
    {
        record[1] = 2;
        record[3] = 2; // has a thread
        BinaryPrimitives.WriteUInt32BigEndian(record.AsSpan(8), number);
        Times(record, time);
        BinaryPrimitives.WriteUInt16BigEndian(record.AsSpan(42), mode);
        BinaryPrimitives.WriteUInt32BigEndian(record.AsSpan(44), special);
        Encoding.ASCII.GetBytes(type).CopyTo(record, 48);
    }

    private static byte[] CatalogKey(uint parent, string name)
    {
        var key = new byte[8 + name.Length * 2];
        BinaryPrimitives.WriteUInt16BigEndian(key, (ushort)(key.Length - 2));
        BinaryPrimitives.WriteUInt32BigEndian(key.AsSpan(2), parent);
        BinaryPrimitives.WriteUInt16BigEndian(key.AsSpan(6), (ushort)name.Length);
        Encoding.BigEndianUnicode.GetBytes(name).CopyTo(key, 8);
        return key;
    }

    private static byte[] ExtentsKey(uint file, byte kind, uint first)
    {
        var key = new byte[12];
        key[1] = 10;
        key[2] = kind;
        BinaryPrimitives.WriteUInt32BigEndian(key.AsSpan(4), file);
        BinaryPrimitives.WriteUInt32BigEndian(key.AsSpan(8), first);
        return key;
    }

    private static byte[] AttributeKey(uint file)
    {
        const string name = "com.apple.decmpfs";
        var key = new byte[14 + name.Length * 2];
        BinaryPrimitives.WriteUInt16BigEndian(key, (ushort)(key.Length - 2));
        BinaryPrimitives.WriteUInt32BigEndian(key.AsSpan(4), file);
        BinaryPrimitives.WriteUInt16BigEndian(key.AsSpan(12), (ushort)name.Length);
        Encoding.BigEndianUnicode.GetBytes(name).CopyTo(key, 14);
        return key;
    }

    private static byte[] InlineAttribute(byte[] value)
    {
        var record = new byte[(16 + value.Length + 1) & ~1];
        record[3] = 0x10;
        BinaryPrimitives.WriteInt32BigEndian(record.AsSpan(12), value.Length);
        value.CopyTo(record, 16);
        return record;
    }

    // ───────────────────────── B-trees ─────────────────────────

    /// <summary>A B-tree of the records in order; <paramref name="places"/> gives where each one's data lies in it.</summary>
    /// <param name="attributes">2: big keys; 4: index keys as long as they are.</param>
    /// <param name="indexKey">Makes an index node's key of a record's; null when they are the same.</param>
    internal static byte[] Tree(List<(byte[] Key, byte[] Data)> records, int nodeSize, ushort maxKey, byte compare, uint attributes, out int[] places,
        Func<byte[], byte[]>? indexKey = null)
    {
        places = new int[records.Count];
        var nodes = new List<byte[]> { new byte[nodeSize] };
        var level = records;
        var (height, root, firstLeaf, lastLeaf) = (0, 0, 0, 0);
        while (level.Count > 0)
        {
            height++;
            var above = new List<(byte[] Key, byte[] Data)>();
            var (at, start) = (0, nodes.Count);
            while (at < level.Count)
            {
                var node = new byte[nodeSize];
                var (used, count) = (14, 0);
                var number = nodes.Count;
                var firstKey = level[at].Key;
                while (at < level.Count && used + level[at].Key.Length + level[at].Data.Length + 2 * (count + 2) <= nodeSize)
                {
                    BinaryPrimitives.WriteUInt16BigEndian(node.AsSpan(nodeSize - 2 * (count + 1)), (ushort)used);
                    level[at].Key.CopyTo(node, used);
                    used += level[at].Key.Length;
                    if (height == 1)
                        places[at] = number * nodeSize + used;
                    level[at].Data.CopyTo(node, used);
                    used += level[at].Data.Length;
                    count++;
                    at++;
                }
                if (count == 0)
                    throw new InvalidOperationException("a record is larger than a node");
                BinaryPrimitives.WriteUInt16BigEndian(node.AsSpan(nodeSize - 2 * (count + 1)), (ushort)used);
                BinaryPrimitives.WriteInt32BigEndian(node, at < level.Count ? number + 1 : 0);
                BinaryPrimitives.WriteInt32BigEndian(node.AsSpan(4), number > start ? number - 1 : 0);
                node[8] = height == 1 ? (byte)0xFF : (byte)0;
                node[9] = (byte)height;
                BinaryPrimitives.WriteUInt16BigEndian(node.AsSpan(10), (ushort)count);
                nodes.Add(node);
                var child = new byte[4];
                BinaryPrimitives.WriteInt32BigEndian(child, number);
                above.Add((height == 1 && indexKey is not null ? indexKey(firstKey) : firstKey, child));
            }
            if (height == 1)
                (firstLeaf, lastLeaf) = (start, nodes.Count - 1);
            root = nodes.Count - 1;
            if (above.Count == 1)
                break;
            level = above;
        }
        var head = nodes[0].AsSpan();
        head[8] = 1;
        head[11] = 3;
        var h = head[14..];
        BinaryPrimitives.WriteUInt16BigEndian(h, (ushort)height);
        BinaryPrimitives.WriteInt32BigEndian(h[2..], root);
        BinaryPrimitives.WriteInt32BigEndian(h[6..], records.Count);
        BinaryPrimitives.WriteInt32BigEndian(h[10..], firstLeaf);
        BinaryPrimitives.WriteInt32BigEndian(h[14..], lastLeaf);
        BinaryPrimitives.WriteUInt16BigEndian(h[18..], (ushort)nodeSize);
        BinaryPrimitives.WriteUInt16BigEndian(h[20..], maxKey);
        BinaryPrimitives.WriteInt32BigEndian(h[22..], nodes.Count);
        BinaryPrimitives.WriteInt32BigEndian(h[32..], nodeSize);
        h[37] = compare;
        BinaryPrimitives.WriteUInt32BigEndian(h[38..], attributes);
        foreach (var (i, offset) in new[] { 14, 120, 248, nodeSize - 8 }.Index())
            BinaryPrimitives.WriteUInt16BigEndian(head[(nodeSize - 2 * (i + 1))..], (ushort)offset);
        for (var n = 0; n < nodes.Count; n++)
            head[248 + n / 8] |= (byte)(0x80 >> n % 8);
        return [.. nodes.SelectMany(n => n)];
    }
}

/// <summary>Packs files the way macOS compresses them (sys/decmpfs.h): a header attribute, and a resource fork when it doesn't fit there.</summary>
internal static class DecmpfsBuilder
{
    private const int Chunk = 65536, MostInAttribute = 3802;

    public static (byte[] Attribute, byte[]? ResourceFork) Pack(byte[] data, MacCompression method)
    {
        var chunks = data.Chunk(Chunk).Select(c => PackChunk(c, method)).ToList();
        var inline = chunks.Count == 1 && chunks[0].Length + 16 <= MostInAttribute;
        var kind = method switch { MacCompression.Zlib => 3, MacCompression.Lzvn => 7, MacCompression.Stored => 9, _ => 11 } + (inline ? 0 : 1);
        var header = new byte[16];
        "fpmc"u8.CopyTo(header);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(4), kind);
        BinaryPrimitives.WriteInt64LittleEndian(header.AsSpan(8), data.Length);
        if (inline)
            return ([.. header, .. chunks[0]], null);
        var fork = new MemoryStream();
        var number = new byte[4];
        void Little(int value)
        {
            BinaryPrimitives.WriteInt32LittleEndian(number, value);
            fork.Write(number);
        }
        void Big(int value)
        {
            BinaryPrimitives.WriteInt32BigEndian(number, value);
            fork.Write(number);
        }
        if (method == MacCompression.Zlib)
        {
            // A resource fork with one resource: header, padding to 256, the data, and the map (as macOS writes it).
            var table = 4 + chunks.Count * 8;
            var length = table + chunks.Sum(c => c.Length);
            foreach (var value in new[] { 256, 256 + 4 + length, 4 + length, 50 })
                Big(value);
            fork.SetLength(256);
            fork.Position = 256;
            Big(length);
            Little(chunks.Count);
            var at = table;
            foreach (var chunk in chunks)
            {
                Little(at);
                Little(chunk.Length);
                at += chunk.Length;
            }
            foreach (var chunk in chunks)
                fork.Write(chunk);
            byte[] map = [.. new byte[24], 0, 28, 0, 50, 0, 0, (byte)'c', (byte)'m', (byte)'p', (byte)'f', 0, 0, 0, 10, 0, 1, 0xFF, 0xFF, .. new byte[8]];
            fork.Write(map);
            return (header, fork.ToArray());
        }
        var place = 4 * (chunks.Count + 1);
        Little(place);
        foreach (var chunk in chunks)
            Little(place += chunk.Length);
        foreach (var chunk in chunks)
            fork.Write(chunk);
        return (header, fork.ToArray());
    }

    private static byte[] PackChunk(byte[] chunk, MacCompression method)
    {
        byte[] packed;
        byte marker;
        switch (method)
        {
            case MacCompression.Zlib:
                {
                    var output = new MemoryStream();
                    using (var zlib = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true))
                        zlib.Write(chunk);
                    (packed, marker) = (output.ToArray(), 0xFF);
                    break;
                }
            case MacCompression.Lzvn:
                // The opcodes of one LZVN block, without its header and the stream's end.
                (packed, marker) = (LzfseBuilders.Encode(chunk, [LzfseBlock.Lzvn], Chunk)[12..^4], 0x06);
                break;
            case MacCompression.Lzfse:
                (packed, marker) = (LzfseBuilders.Encode(chunk, [LzfseBlock.FseV2]), 0xFF);
                break;
            default:
                (packed, marker) = ([], 0xCC);
                break;
        }
        return packed.Length == 0 || packed.Length >= chunk.Length ? [marker, .. chunk] : packed;
    }
}
