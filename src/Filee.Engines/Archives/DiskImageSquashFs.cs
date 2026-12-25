// Reads SquashFS 4.0 images: Snap packages, live systems, router firmware, and the part of an AppImage behind its program.
// Written from the Linux kernel's description of the format (Documentation/filesystems/squashfs.rst) and its on-disk
// structures. Everything is little endian.
//
//   Superblock (96 bytes): "hsqs", number of inodes u32 at 4, block size u32 at 12 (4 KB to 1 MB), number of fragments u32
//     at 16, compressor u16 at 20, log2 of the block size u16 at 22, version u16 at 28 and 30, reference of the root folder's
//     inode u64 at 32, bytes in use u64 at 40, then where the tables lie (u64): inodes at 64, folders at 72, fragments at 80.
//   Metadata lies in blocks of 8 KB: a u16 (bit 15: stored as it is; the others the size in the file) and the data. What
//     is in them runs on from one block to the next. A reference is where the block lies in its table, times 65536, and a
//     place in the unpacked block.
//   Inode: type u16, permissions u16, owner u16, group u16, changed u32, number u32, then by type (8 more for the longer
//     ones): folder (1, 8) where its list lies and the list's size plus 3; file (2, 9) where its blocks start, size,
//     fragment number, place in the fragment, and the size of each block (bit 24: stored; 0: a block of zeros); link
//     (3, 10) the length of its target and the target. The rest (4 to 7, 11 to 14) are devices, pipes and sockets.
//   Folder list: runs of up to 256 entries: their number minus 1, the inodes' block and a number, u32 each; then per entry
//     the place in that block u16, i16, type u16, length of the name minus 1 u16 and the name.
//   Fragment: the end of a file that doesn't fill a block, together with others' in one block. The table points (u64) to
//     metadata blocks of 512 entries: where the block lies u64, its size u32, four bytes unused.
//   Data and metadata blocks are packed one by one: zlib (1), LZMA (2, the .lzma format), XZ (4), LZ4 (5) or zstd (6). LZO
//     (3) is refused by name, and so are the versions before 4.0.
//
// An AppImage is a program with the image right behind it. The program's end is what its ELF header says: the section
// table's, or that of the last section when it lies further on. Nothing is searched for.
//
// Limits: every place and size is checked against the image, blocks against the block size, folders against a depth and
// each may appear once, the entries against the entry cap; the list of a file's blocks is read as the file is, so its
// size costs no memory; links' targets are capped. Extended attributes are left out.

using System.Buffers;
using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using Filee.Engines.Archives.Lzma;
using SharpCompress.Compressors.ZStandard;

namespace Filee.Engines.Archives;

internal enum SquashFsKind
{
    Folder,
    File,
    Link,

    /// <summary>A device, pipe or socket.</summary>
    Other,
}

/// <summary>An entry of a SquashFS image.</summary>
/// <param name="Mode">The Unix permissions.</param>
/// <param name="Target">Where a link leads.</param>
internal sealed record SquashFsEntry(string Path, SquashFsKind Kind, long Size, int Mode, DateTime? Modified, string? Target, Func<Stream>? Open);

/// <summary>One SquashFS image, read in-process.</summary>
internal sealed class DiskImageSquashFs : IDisposable
{
    private const int MaxDepth = 128;
    private const int SuperblockSize = 96;
    private const int MetadataSize = 8192;
    private const int StoredBlock = 1 << 24;
    private const uint NoFragment = uint.MaxValue;

    /// <summary>The longest path Linux takes.</summary>
    private const int MaxTarget = 4096;

    /// <summary>Unpacked metadata blocks kept (32 MB).</summary>
    private const int MetadataKept = 4096;

    private const int FragmentsKept = 4;

    private readonly Stream _image;
    private readonly string _name;
    private readonly long _length;
    private readonly int _blockSize;
    private readonly int _compressor;
    private readonly uint _fragments;
    private readonly long _root, _inodes, _folders, _fragmentTable;
    private readonly Dictionary<long, (byte[] Data, long Next)> _metadata = [];
    private readonly List<(uint Number, byte[] Data)> _fragmentBlocks = [];
    private Decompressor? _zstd;

    /// <summary>A SquashFS image, of any version, at the start of <paramref name="head"/>.</summary>
    public static bool Detect(ReadOnlySpan<byte> head) => head.Length >= SuperblockSize && (head[..4].SequenceEqual("hsqs"u8) || head[..4].SequenceEqual("sqsh"u8));

    /// <summary>
    /// Where the SquashFS image of <paramref name="file"/> starts: at 0, behind the program of an AppImage, or null when
    /// neither place has one.
    /// </summary>
    public static long? Find(Stream file)
    {
        if (Detect(DiskImagePartitions.ReadAt(file, 0, SuperblockSize)))
            return 0;
        return ProgramEnd(file) is { } end && Detect(DiskImagePartitions.ReadAt(file, end, SuperblockSize)) ? end : null;
    }

    /// <summary>Where an ELF program ends by its header (ELF specification, chapter 1); null when it isn't one or doesn't say.</summary>
    private static long? ProgramEnd(Stream file)
    {
        var head = DiskImagePartitions.ReadAt(file, 0, 64);
        if (head.Length < 64 || !head.AsSpan(0, 4).SequenceEqual((ReadOnlySpan<byte>)[0x7F, (byte)'E', (byte)'L', (byte)'F']) || head[4] is not (1 or 2) || head[5] is not (1 or 2))
            return null;
        var (wide, big) = (head[4] == 2, head[5] == 2);
        ushort U16(byte[] data, int at) => big ? BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(at)) : BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(at));
        ulong Word(byte[] data, int at) => wide
            ? big ? BinaryPrimitives.ReadUInt64BigEndian(data.AsSpan(at)) : BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(at))
            : big ? BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(at)) : BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(at));

        var table = Word(head, wide ? 0x28 : 0x20);
        int size = U16(head, wide ? 0x3A : 0x2E), count = U16(head, wide ? 0x3C : 0x30);
        if (count == 0 || size != (wide ? 64 : 40) || table > (ulong)file.Length)
            return null;
        var last = DiskImagePartitions.ReadAt(file, (long)table + (count - 1) * size, size);
        if (last.Length < size)
            return null;
        var end = table + (ulong)(count * size);
        // A section without data in the file (type 8) says a size all the same.
        var type = big ? BinaryPrimitives.ReadUInt32BigEndian(last.AsSpan(4)) : BinaryPrimitives.ReadUInt32LittleEndian(last.AsSpan(4));
        if (type != 8)
        {
            var (start, length) = (Word(last, wide ? 0x18 : 0x10), Word(last, wide ? 0x20 : 0x14));
            if (start > (ulong)file.Length || length > (ulong)file.Length)
                return null;
            end = Math.Max(end, start + length);
        }
        return end < (ulong)file.Length ? (long)end : null;
    }

    public DiskImageSquashFs(Stream image, string archiveName)
    {
        _image = image;
        _name = archiveName;
        var super = DiskImagePartitions.ReadAt(image, 0, SuperblockSize);
        if (!Detect(super))
            throw Damaged("invalid superblock");
        var (major, minor) = (BinaryPrimitives.ReadUInt16LittleEndian(super.AsSpan(28)), BinaryPrimitives.ReadUInt16LittleEndian(super.AsSpan(30)));
        if (super[0] == 's' || major < 4)
            throw new NotSupportedException("a SquashFS image older than version 4.0");
        if ((major, minor) != (4, 0))
            throw new NotSupportedException($"SquashFS version {major}.{minor}");
        _blockSize = BinaryPrimitives.ReadInt32LittleEndian(super.AsSpan(12));
        _compressor = BinaryPrimitives.ReadUInt16LittleEndian(super.AsSpan(20));
        if (_blockSize is < 4096 or > 1 << 20 || !System.Numerics.BitOperations.IsPow2(_blockSize)
            || BinaryPrimitives.ReadUInt16LittleEndian(super.AsSpan(22)) != System.Numerics.BitOperations.Log2((uint)_blockSize))
        {
            throw Damaged("invalid superblock");
        }
        if (_compressor is not (1 or 2 or 4 or 5 or 6))
            throw new NotSupportedException(_compressor == 3 ? "a SquashFS image packed with LZO" : $"a SquashFS image packed with method {_compressor}");
        _fragments = BinaryPrimitives.ReadUInt32LittleEndian(super.AsSpan(16));
        _root = BinaryPrimitives.ReadInt64LittleEndian(super.AsSpan(32));
        _length = BinaryPrimitives.ReadInt64LittleEndian(super.AsSpan(40));
        _inodes = BinaryPrimitives.ReadInt64LittleEndian(super.AsSpan(64));
        _folders = BinaryPrimitives.ReadInt64LittleEndian(super.AsSpan(72));
        _fragmentTable = BinaryPrimitives.ReadInt64LittleEndian(super.AsSpan(80));
        if (_length > image.Length)
            throw Damaged("the image is cut short");
        if (_length < SuperblockSize || !Inside(_inodes) || !Inside(_folders) || _fragments > 0 && !Inside(_fragmentTable))
            throw Damaged("invalid superblock");
    }

    private bool Inside(long at) => at >= SuperblockSize && at < _length;

    private Exception Damaged(string detail) => ArchiveSafety.Damaged(_name, detail);

    public void Dispose() => _zstd?.Dispose();

    /// <summary>
    /// The files and folders below the root, their paths under <paramref name="prefix"/> ("" for the top), counted
    /// against <paramref name="nodes"/>' limit.
    /// </summary>
    public void Walk(string prefix, List<DiskImageNode> nodes, NameTally names, CancellationToken cancellationToken)
    {
        foreach (var entry in Entries(withTargets: false, cancellationToken))
        {
            if (nodes.Count >= ArchiveSafety.EntryLimit)
                throw ArchiveSafety.TooManyEntries(_name);
            var path = prefix.Length == 0 ? entry.Path : prefix + "/" + entry.Path;
            names.Add(path);
            var modified = entry.Modified?.Year < 1980 ? null : entry.Modified;
            nodes.Add(new DiskImageNode(path, entry.Kind == SquashFsKind.Folder, entry.Kind is SquashFsKind.Link or SquashFsKind.Other,
                entry.Size, modified, entry.Open));
        }
    }

    /// <summary>Everything below the root, a folder before what is in it, with "/" between the names.</summary>
    /// <param name="withTargets">Whether to read where links lead.</param>
    public IEnumerable<SquashFsEntry> Entries(bool withTargets, CancellationToken cancellationToken)
    {
        var visited = new HashSet<long>();
        var stack = new Stack<(long Inode, string Path, int Depth)>();
        stack.Push((_root, "", 0));
        var count = 0;
        while (stack.TryPop(out var at))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!visited.Add(at.Inode))
                throw Damaged("its folders form a loop");
            foreach (var (name, inode) in List(at.Inode))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (++count > ArchiveSafety.EntryLimit)
                    throw ArchiveSafety.TooManyEntries(_name);
                var entry = Read(inode, at.Path.Length == 0 ? name : at.Path + "/" + name, withTargets);
                yield return entry;
                if (entry.Kind != SquashFsKind.Folder)
                    continue;
                if (at.Depth >= MaxDepth)
                    throw Damaged("the folders are nested too deeply");
                stack.Push((inode, entry.Path, at.Depth + 1));
            }
        }
    }

    // ───────── Inodes and folders ─────────

    private SquashFsEntry Read(long inode, string path, bool withTargets)
    {
        var data = new Metadata(this, _inodes, inode);
        Span<byte> head = stackalloc byte[16];
        data.Read(head);
        int type = BinaryPrimitives.ReadUInt16LittleEndian(head), mode = BinaryPrimitives.ReadUInt16LittleEndian(head[2..]) & 0xFFF;
        DateTime? modified = DateTimeOffset.FromUnixTimeSeconds(BinaryPrimitives.ReadUInt32LittleEndian(head[8..])).LocalDateTime;
        switch (type)
        {
            case 1 or 8:
                return new SquashFsEntry(path, SquashFsKind.Folder, 0, mode, modified, null, null);
            case 2 or 9:
                var size = OpenFile(inode).Length;
                return new SquashFsEntry(path, SquashFsKind.File, size, mode, modified, null, () => OpenFile(inode));
            case 3 or 10:
                string? target = null;
                if (withTargets)
                {
                    Span<byte> link = stackalloc byte[8];
                    data.Read(link);
                    var length = BinaryPrimitives.ReadUInt32LittleEndian(link[4..]);
                    if (length is 0 or > MaxTarget)
                        throw Damaged("a link's target is out of bounds");
                    var bytes = new byte[length];
                    data.Read(bytes);
                    target = Encoding.UTF8.GetString(bytes);
                }
                return new SquashFsEntry(path, SquashFsKind.Link, 0, mode, modified, target, null);
            case (>= 4 and <= 7) or (>= 11 and <= 14):
                return new SquashFsEntry(path, SquashFsKind.Other, 0, mode, modified, null, null);
            default:
                throw Damaged("an inode is of no known type");
        }
    }

    /// <summary>The names in a folder and their inodes.</summary>
    private IEnumerable<(string Name, long Inode)> List(long folder)
    {
        var inode = new Metadata(this, _inodes, folder);
        var fields = new byte[16];
        inode.Read(fields);
        long start, size;
        int offset;
        switch (BinaryPrimitives.ReadUInt16LittleEndian(fields))
        {
            case 1:
                inode.Read(fields);
                start = BinaryPrimitives.ReadUInt32LittleEndian(fields);
                size = BinaryPrimitives.ReadUInt16LittleEndian(fields.AsSpan(8));
                offset = BinaryPrimitives.ReadUInt16LittleEndian(fields.AsSpan(10));
                break;
            case 8:
                inode.Read(fields);
                size = BinaryPrimitives.ReadUInt32LittleEndian(fields.AsSpan(4));
                start = BinaryPrimitives.ReadUInt32LittleEndian(fields.AsSpan(8));
                inode.Read(fields.AsSpan(0, 4));
                offset = BinaryPrimitives.ReadUInt16LittleEndian(fields.AsSpan(2));
                break;
            default:
                throw Damaged("a folder's inode is of another type");
        }
        size -= 3;
        if (size <= 0)
            yield break;
        var list = new Metadata(this, _folders, (start << 16) | (uint)offset);
        while (size > 0)
        {
            size -= 12;
            if (size < 0)
                throw Damaged("a folder's list is out of bounds");
            list.Read(fields.AsSpan(0, 12));
            var count = BinaryPrimitives.ReadUInt32LittleEndian(fields);
            long block = BinaryPrimitives.ReadUInt32LittleEndian(fields.AsSpan(4));
            if (count > 255)
                throw Damaged("a folder's list is out of bounds");
            for (var i = 0; i <= count; i++)
            {
                list.Read(fields.AsSpan(0, 8));
                int place = BinaryPrimitives.ReadUInt16LittleEndian(fields), length = BinaryPrimitives.ReadUInt16LittleEndian(fields.AsSpan(6)) + 1;
                size -= 8 + length;
                if (length > 256 || size < 0)
                    throw Damaged("a folder's list is out of bounds");
                var bytes = new byte[length];
                list.Read(bytes);
                var name = Encoding.UTF8.GetString(bytes);
                if (name is "." or ".." || name.AsSpan().IndexOfAny('/', '\0') >= 0)
                    throw Damaged("a name in it is no file name");
                yield return (name, (block << 16) | (uint)place);
            }
        }
    }

    // ───────── Metadata ─────────

    /// <summary>Reads on from a place in a table, over the ends of its blocks.</summary>
    private sealed class Metadata
    {
        private readonly DiskImageSquashFs _owner;
        private byte[] _data;
        private long _next;
        private int _at;

        public Metadata(DiskImageSquashFs owner, long table, long reference)
        {
            _owner = owner;
            _at = (int)(reference & 0xFFFF);
            var block = reference >>> 16;
            if (block > owner._length)
                throw owner.Damaged("a table entry lies outside the image");
            (_data, _next) = owner.MetadataBlock(table + block);
            if (_at > _data.Length)
                throw owner.Damaged("a table entry lies outside its block");
        }

        public void Read(Span<byte> to)
        {
            while (!to.IsEmpty)
            {
                if (_at == _data.Length)
                {
                    (_data, _next) = _owner.MetadataBlock(_next);
                    _at = 0;
                }
                var take = Math.Min(to.Length, _data.Length - _at);
                _data.AsSpan(_at, take).CopyTo(to);
                _at += take;
                to = to[take..];
            }
        }
    }

    private (byte[] Data, long Next) MetadataBlock(long at)
    {
        if (_metadata.TryGetValue(at, out var known))
            return known;
        if (at < SuperblockSize || at + 2 > _length)
            throw Damaged("a table block lies outside the image");
        Span<byte> head = stackalloc byte[2];
        _image.Position = at;
        _image.ReadExactly(head);
        var word = BinaryPrimitives.ReadUInt16LittleEndian(head);
        var size = word & 0x7FFF;
        if (size is 0 or > MetadataSize)
            throw Damaged("a table block's size is out of bounds");
        var data = new byte[MetadataSize];
        var length = ReadBlock(at + 2, size, stored: (word & 0x8000) != 0, data);
        if (length == 0)
            throw Damaged("a table block is empty");
        if (_metadata.Count >= MetadataKept)
            _metadata.Clear();
        return _metadata[at] = (length == data.Length ? data : data[..length], at + 2 + size);
    }

    // ───────── Files ─────────

    private FileStreamOf OpenFile(long inode)
    {
        var data = new Metadata(this, _inodes, inode);
        Span<byte> fields = stackalloc byte[40];
        data.Read(fields[..16]);
        long start, size;
        uint fragment, offset;
        if (BinaryPrimitives.ReadUInt16LittleEndian(fields) == 2)
        {
            data.Read(fields[..16]);
            start = BinaryPrimitives.ReadUInt32LittleEndian(fields);
            fragment = BinaryPrimitives.ReadUInt32LittleEndian(fields[4..]);
            offset = BinaryPrimitives.ReadUInt32LittleEndian(fields[8..]);
            size = BinaryPrimitives.ReadUInt32LittleEndian(fields[12..]);
        }
        else
        {
            data.Read(fields);
            start = BinaryPrimitives.ReadInt64LittleEndian(fields);
            size = BinaryPrimitives.ReadInt64LittleEndian(fields[8..]);
            fragment = BinaryPrimitives.ReadUInt32LittleEndian(fields[28..]);
            offset = BinaryPrimitives.ReadUInt32LittleEndian(fields[32..]);
        }
        if (size < 0 || start < 0 || start > _length)
            throw Damaged("a file's size or place is out of bounds");
        return new FileStreamOf(this, data, start, size, fragment, offset);
    }

    /// <summary>A file's data: its blocks one after the other, then its part of a fragment.</summary>
    private sealed class FileStreamOf(DiskImageSquashFs owner, Metadata sizes, long start, long size, uint fragment, uint offset) : ReadOnlyDecoderStream
    {
        private readonly long _inBlocks = fragment == NoFragment ? size : size / owner._blockSize * owner._blockSize;
        private long _position = start;
        private long _done;
        private byte[]? _block;
        private int _at, _end;

        public override long Length => size;

        public override int Read(Span<byte> buffer)
        {
            if (buffer.IsEmpty || _done == size)
                return 0;
            if (_at == _end)
                Next();
            var take = Math.Min(buffer.Length, _end - _at);
            _block.AsSpan(_at, take).CopyTo(buffer);
            _at += take;
            _done += take;
            return take;
        }

        private void Next()
        {
            if (_done == _inBlocks)
            {
                // The rest of the file, less than a block.
                _block = owner.Fragment(fragment);
                var length = (int)(size - _done);
                if (offset > _block.Length || length > _block.Length - offset)
                    throw owner.Damaged("a file's end lies outside its fragment");
                (_at, _end) = ((int)offset, (int)offset + length);
                return;
            }
            var unpacked = (int)Math.Min(owner._blockSize, _inBlocks - _done);
            Span<byte> field = stackalloc byte[4];
            sizes.Read(field);
            var word = BinaryPrimitives.ReadUInt32LittleEndian(field);
            _block ??= new byte[owner._blockSize];
            (_at, _end) = (0, unpacked);
            if (word == 0)
            {
                _block.AsSpan(0, unpacked).Clear();
                return;
            }
            var packed = (int)(word & (StoredBlock - 1));
            if (word >= StoredBlock * 2 || packed == 0 || packed > owner._blockSize
                || owner.ReadBlock(_position, packed, (word & StoredBlock) != 0, _block.AsSpan(0, unpacked)) != unpacked)
            {
                throw owner.Damaged("a file's block unpacks to another size");
            }
            _position += packed;
        }
    }

    private byte[] Fragment(uint number)
    {
        var known = _fragmentBlocks.FindIndex(f => f.Number == number);
        if (known >= 0)
            return _fragmentBlocks[known].Data;
        if (number >= _fragments)
            throw Damaged("a file's fragment doesn't exist");
        Span<byte> entry = stackalloc byte[16];
        var pointer = _fragmentTable + number / 512 * 8;
        if (pointer + 8 > _length)
            throw Damaged("the fragment table lies outside the image");
        _image.Position = pointer;
        _image.ReadExactly(entry[..8]);
        var table = BinaryPrimitives.ReadInt64LittleEndian(entry);
        if (!Inside(table))
            throw Damaged("the fragment table lies outside the image");
        new Metadata(this, table, number % 512 * 16).Read(entry);
        var (at, word) = (BinaryPrimitives.ReadInt64LittleEndian(entry), BinaryPrimitives.ReadUInt32LittleEndian(entry[8..]));
        var packed = (int)(word & (StoredBlock - 1));
        if (word >= StoredBlock * 2 || packed == 0 || packed > _blockSize || at < 0 || at > _length)
            throw Damaged("a fragment's size or place is out of bounds");
        var data = new byte[_blockSize];
        var length = ReadBlock(at, packed, (word & StoredBlock) != 0, data);
        if (_fragmentBlocks.Count == FragmentsKept)
            _fragmentBlocks.RemoveAt(0);
        data = data[..length];
        _fragmentBlocks.Add((number, data));
        return data;
    }

    // ───────── Blocks ─────────

    /// <summary>Reads a block and unpacks it into <paramref name="to"/>, which it may not go beyond; its unpacked size.</summary>
    private int ReadBlock(long at, int size, bool stored, Span<byte> to)
    {
        if (at < SuperblockSize || at + size > _length)
            throw Damaged("a block lies outside the image");
        _image.Position = at;
        if (stored)
        {
            if (size > to.Length)
                throw Damaged("a block unpacks to more than its size");
            _image.ReadExactly(to[..size]);
            return size;
        }
        var packed = ArrayPool<byte>.Shared.Rent(size);
        try
        {
            _image.ReadExactly(packed, 0, size);
            return Unpack(packed, size, to);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(packed);
        }
    }

    private int Unpack(byte[] packed, int size, Span<byte> to)
    {
        try
        {
            switch (_compressor)
            {
                case 5:
                    return Lz4(packed.AsSpan(0, size), to, _name);
                case 6:
                    return (_zstd ??= new Decompressor()).Unwrap(packed.AsSpan(0, size), to);
            }
            if (_compressor == 4 && !packed.AsSpan(0, size).StartsWith((ReadOnlySpan<byte>)[0xFD, (byte)'7', (byte)'z', (byte)'X', (byte)'Z', 0]))
                throw Damaged("a block isn't xz data");
            using var data = new MemoryStream(packed, 0, size, writable: false);
            using Stream decoder = _compressor switch
            {
                1 => new ZLibStream(data, CompressionMode.Decompress),
                2 => Lzma(data),
                // Blocks of at most 1 MB need no dictionary beyond that.
                _ => new XzReader(data, _name, maxDictionary: 1 << 24),
            };
            var length = decoder.ReadAtLeast(to, to.Length, throwOnEndOfStream: false);
            if (length == to.Length && decoder.ReadByte() >= 0)
                throw Damaged("a block unpacks to more than its size");
            return length;
        }
        catch (ZstdException ex)
        {
            throw ArchiveSafety.Damaged(_name, "zstd: " + ex.Message, ex);
        }
    }

    /// <summary>The .lzma format: properties, dictionary size u32, unpacked size u64 (all ones: up to an end marker).</summary>
    private LzmaRawReader Lzma(MemoryStream data)
    {
        Span<byte> head = stackalloc byte[13];
        if (data.ReadAtLeast(head, head.Length, throwOnEndOfStream: false) < head.Length || LzmaProperties.FromByte(head[0]) is not { } properties)
            throw Damaged("the LZMA properties are out of range");
        var size = BinaryPrimitives.ReadInt64LittleEndian(head[5..]);
        if (size is < -1 or > 1 << 20)
            throw Damaged("a block unpacks to more than its size");
        return new LzmaRawReader(data, properties, Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(head[1..]), 1 << 20), size);
    }

    /// <summary>
    /// An LZ4 block (LZ4 Block Format Description): a token (literals in the high four bits, match length minus 4 in the low
    /// ones, 15 goes on in the bytes that follow while they are 255), the literals, how far back the match lies u16. The
    /// last one has only literals.
    /// </summary>
    internal static int Lz4(ReadOnlySpan<byte> from, Span<byte> to, string name)
    {
        var (at, done) = (0, 0);
        while (at < from.Length)
        {
            var token = from[at++];
            var literals = Length(from, token >> 4, ref at);
            if (literals > from.Length - at || literals > to.Length - done)
                throw Invalid();
            from.Slice(at, literals).CopyTo(to[done..]);
            at += literals;
            done += literals;
            if (at == from.Length)
                break;
            if (from.Length - at < 2)
                throw Invalid();
            int back = BinaryPrimitives.ReadUInt16LittleEndian(from[at..]);
            at += 2;
            var match = Length(from, token & 15, ref at) + 4;
            if (back == 0 || back > done || match > to.Length - done)
                throw Invalid();
            // What is copied may have just been written.
            for (var left = match; left > 0;)
            {
                var step = Math.Min(left, back);
                to.Slice(done - back, step).CopyTo(to[done..]);
                done += step;
                left -= step;
            }
        }
        return done;

        Exception Invalid() => ArchiveSafety.Damaged(name, "the LZ4 data is invalid");

        int Length(ReadOnlySpan<byte> from, int length, ref int at)
        {
            if (length < 15)
                return length;
            for (; ; )
            {
                if (at >= from.Length)
                    throw Invalid();
                var more = from[at++];
                length += more;
                if (more != 255)
                    return length;
            }
        }
    }
}
