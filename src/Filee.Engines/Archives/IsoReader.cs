// Reads ISO 9660 disc images with Joliet and Rock Ridge names. From sector 16 on (2048 bytes each) come the volume
// descriptors: type 1 the primary one, type 2 a supplementary one (Joliet when its escape sequence is "%/@", "%/C" or
// "%/E": names in UCS-2 big endian), 255 the end. Each holds the root directory record at offset 156 and the block
// size at 128. A directory is a run of records that never cross a block:
//
//   length u8, extended length u8, extent u32 LE+BE, data length u32 LE+BE, date 7 bytes, flags u8 (1 hidden,
//   2 directory, 4 associated, 0x80 more extents follow), unit size u8, gap u8, volume u16 LE+BE, name length u8,
//   name ("NAME.EXT;1"; 0 is "." and 1 is ".."), a pad byte for even lengths, then the System Use area
//
// An interleaved file (unit size and gap not 0) is recorded a unit of blocks at a time with gap blocks between.
//
// Rock Ridge (SUSP entries in the System Use area, announced by "SP" in the root's "." record): NM the real name,
// PX the Unix mode, SL a symbolic link, CL / RE a directory moved out of a deep tree and back, CE more entries in
// another block. Names come from Rock Ridge when present, else from Joliet, else the plain ISO 9660 names.
// Directories that point back at a folder already read (a loop), extents beyond the image, deep trees and huge
// listings are refused. UDF images (Windows install discs) are read by DiskImageReader, which also calls this reader for
// an ISO 9660 volume in a partition.
//
// Boot images ("El Torito" Bootable CD-ROM Format 1.0) are not files of the disc: descriptor type 0 named EL TORITO
// SPECIFICATION has the block of the boot catalog (u32 at 71), 32-byte entries: a check entry (1, platform, the 16-bit
// sum of it all is 0, 55 AA at its end), the default image, then for each further platform a header (0x90, 0x91 the
// last; platform, how many images u16) and its images. An image has a mark (0x88 bootable, 0 not), its kind (0 none, 1
// to 3 a floppy of 1.2, 1.44 or 2.88 MB, 4 a hard disk), the 512-byte sectors the BIOS loads (u16 at 6) and its block
// (u32 at 8). They are unpacked to a folder "[BOOT]", by the names 7-Zip gives them, except those that are files of the
// disc too (as on most Linux discs).
//
// Written from ECMA-119, the Joliet specification, IEEE P1282 / P1281 (Rock Ridge, SUSP) and El Torito.

using System.Buffers.Binary;
using System.Text;

namespace Filee.Engines.Archives;

/// <summary>Unpacks ISO 9660 images.</summary>
internal static class IsoReader
{
    private const int SectorSize = 2048;
    private const int FirstDescriptor = 16;
    private const int MaxDescriptors = 64;
    private const int MaxDepth = 64;
    private const long MaxDirectorySize = 16 * 1024 * 1024;
    private const long MaxDirectoryBytes = 256 * 1024 * 1024;
    private const int MaxContinuations = 32;
    private const int MaxBootImages = 32;

    /// <summary>A file's extent: from <c>Block</c>, <c>Size</c> bytes; interleaved, <c>Unit</c> blocks then <c>Gap</c> skipped.</summary>
    private sealed record Extent(long Block, long Size, int Unit = 0, int Gap = 0)
    {
        /// <summary>The block that holds byte <paramref name="offset"/> of the extent's data.</summary>
        public long BlockOf(long offset, int blockSize)
        {
            var index = offset / blockSize;
            return Unit == 0 ? Block + index : Block + index / Unit * (Unit + Gap) + index % Unit;
        }

        /// <summary>How many bytes from <paramref name="offset"/> lie in consecutive blocks.</summary>
        public long RunFrom(long offset, int blockSize) =>
            Math.Min(Size - offset, Unit == 0 ? Size - offset : (Unit - offset / blockSize % Unit) * (long)blockSize - offset % blockSize);
    }

    private sealed class Node
    {
        public required string Path { get; init; }
        public bool IsFolder { get; init; }
        public bool IsLink { get; init; }
        public List<Extent> Extents { get; } = [];
        public DateTime? Modified { get; init; }
        public long Size => Extents.Sum(e => e.Size);
    }

    /// <summary>True when the image carries a UDF file system (NSR02 / NSR03 in its volume recognition area).</summary>
    public static bool HasUdf(string image)
    {
        using var stream = new FileStream(image, FileMode.Open, FileAccess.Read, FileShare.Read, SectorSize);
        var sector = new byte[SectorSize];
        for (var i = 0; i < MaxDescriptors; i++)
        {
            stream.Position = (long)(FirstDescriptor + i) * SectorSize;
            if (stream.ReadAtLeast(sector, 6, throwOnEndOfStream: false) < 6)
                return false;
            var id = sector.AsSpan(1, 5);
            if (id.SequenceEqual("NSR02"u8) || id.SequenceEqual("NSR03"u8))
                return true;
            if (!id.SequenceEqual("CD001"u8) && !id.SequenceEqual("BEA01"u8) && !id.SequenceEqual("TEA01"u8)
                && !id.SequenceEqual("BOOT2"u8) && !id.SequenceEqual("CDW02"u8))
                return false;
        }
        return false;
    }

    /// <summary>True when the image is an ISO 9660 disc.</summary>
    public static bool IsDisc(string image)
    {
        using var stream = new FileStream(image, FileMode.Open, FileAccess.Read, FileShare.Read, SectorSize);
        return Detect(stream);
    }

    public static void Extract(string image, string folder, CancellationToken cancellationToken)
    {
        var name = Path.GetFileName(image);
        using var stream = new FileStream(image, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
        var walker = new Walker(stream, name, cancellationToken);
        var nodes = walker.Walk();
        nodes.AddRange(walker.BootImages());
        ArchiveSafety.CheckListing([.. nodes.Select(n => new ArchiveItem(n.Path, n.IsFolder, n.IsFolder || n.IsLink ? 0 : n.Size, IsLink: n.IsLink))],
            name, stream.Length, folder);

        using var writer = new EntryWriter(folder, new UnpackBudget(name, stream.Length, folder), cancellationToken);
        foreach (var node in nodes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (node.IsFolder)
                writer.AddFolder(node.Path, node.Modified);
            else if (!node.IsLink)
                writer.AddFile(node.Path, new ExtentStream(stream, node.Extents, walker.BlockSize), node.Size, null, node.Modified);
        }
        writer.Finish();
    }

    /// <summary>True when <paramref name="volume"/> starts like an ISO 9660 one.</summary>
    public static bool Detect(Stream volume) =>
        DiskImagePartitions.ReadAt(volume, FirstDescriptor * SectorSize, 6) is { Length: 6 } head && head.AsSpan(1, 5).SequenceEqual("CD001"u8);

    /// <summary>Lists an ISO 9660 volume inside a disk image; returns its label.</summary>
    public static string? List(Stream volume, string name, List<DiskImageNode> nodes, NameTally names, CancellationToken cancellationToken)
    {
        var walker = new Walker(volume, name, cancellationToken);
        var found = walker.Walk();
        found.AddRange(walker.BootImages());
        if (nodes.Count + found.Count > ArchiveSafety.EntryLimit)
            throw ArchiveSafety.TooManyEntries(name);
        foreach (var node in found)
        {
            names.Add(node.Path);
            nodes.Add(new DiskImageNode(node.Path, node.IsFolder, node.IsLink, node.Size, node.Modified,
                node.IsFolder || node.IsLink ? null : () => new ExtentStream(volume, node.Extents, walker.BlockSize)));
        }
        return walker.Label;
    }

    /// <summary>Reads the descriptors and walks the directory tree.</summary>
    private sealed class Walker(Stream stream, string name, CancellationToken cancellationToken)
    {
        private readonly HashSet<long> _visited = [];
        private readonly List<Node> _nodes = [];
        private int _blockSize = SectorSize;
        private long _directoryBytes;
        private bool _joliet;
        private bool _rockRidge;
        private int _suspSkip;
        private long? _bootCatalog;

        /// <summary>The volume's name, if it has one.</summary>
        public string? Label { get; private set; }

        /// <summary>The logical block size (2048 bytes in practice).</summary>
        public int BlockSize => _blockSize;

        public List<Node> Walk()
        {
            byte[]? primary = null, joliet = null;
            var sector = new byte[SectorSize];
            for (var i = 0; i < MaxDescriptors; i++)
            {
                stream.Position = (long)(FirstDescriptor + i) * SectorSize;
                if (stream.ReadAtLeast(sector, SectorSize, throwOnEndOfStream: false) < SectorSize)
                    break;
                if (!sector.AsSpan(1, 5).SequenceEqual("CD001"u8))
                    break;
                if (sector[0] == 255)
                    break;
                if (sector[0] == 0 && sector.AsSpan(7, 23).SequenceEqual("EL TORITO SPECIFICATION"u8))
                    _bootCatalog ??= BinaryPrimitives.ReadUInt32LittleEndian(sector.AsSpan(71));
                if (sector[0] == 1 && primary is null)
                    primary = (byte[])sector.Clone();
                else if (sector[0] == 2 && joliet is null && IsJoliet(sector))
                    joliet = (byte[])sector.Clone();
            }
            if (primary is null)
                throw new NotSupportedException($"{name} has no ISO 9660 file system (a UDF-only or other disc image).");

            _blockSize = BinaryPrimitives.ReadUInt16LittleEndian(primary.AsSpan(128));
            if (_blockSize is not (512 or 1024 or 2048))
                throw ArchiveSafety.Damaged(name, $"unsupported ISO block size {_blockSize}");

            var root = Record.Parse(primary.AsSpan(156, 34), name);
            DetectRockRidge(root);
            if (!_rockRidge && joliet is not null)
            {
                _joliet = true;
                root = Record.Parse(joliet.AsSpan(156, 34), name);
            }
            Label = Encoding.Latin1.GetString(primary.AsSpan(40, 32)).Trim(' ', '\0') is { Length: > 0 } label ? label : null;
            ReadDirectory(root.Block, root.Size, "", 0);
            return _nodes;
        }

        /// <summary>
        /// The boot images that are no files of the disc, and their folder. A catalog that makes no sense counts as none:
        /// the disc's own files are read either way.
        /// </summary>
        public List<Node> BootImages()
        {
            var images = new List<(bool Bootable, int Kind, Extent Extent)>();
            if (_bootCatalog is not { } block || block * SectorSize > stream.Length - 64)
                return [];
            var catalog = DiskImagePartitions.ReadAt(stream, block * SectorSize, 32 * (2 + 2 * MaxBootImages));
            var sum = 0;
            for (var i = 0; i < 32; i += 2)
                sum += BinaryPrimitives.ReadUInt16LittleEndian(catalog.AsSpan(i));
            if (catalog[0] != 1 || catalog[30] != 0x55 || catalog[31] != 0xAA || (sum & 0xFFFF) != 0)
                return [];
            var starts = _nodes.SelectMany(n => n.Extents).Where(e => e.Size > 0).Select(e => e.Block * _blockSize).ToHashSet();
            var last = false;
            var left = 1; // images still to come before the next header
            for (var at = 32; at + 32 <= catalog.Length && images.Count < MaxBootImages; at += 32)
            {
                var entry = catalog.AsSpan(at, 32);
                if (left == 0)
                {
                    if (last || entry[0] is not (0x90 or 0x91))
                        break;
                    last = entry[0] == 0x91;
                    left = BinaryPrimitives.ReadUInt16LittleEndian(entry[2..]);
                    continue;
                }
                if (entry[0] == 0x44)
                    continue; // more about the image before it
                if (entry[0] is not (0x88 or 0))
                    break;
                left--;
                var (kind, sectors, start) = (entry[1] & 0x0F, BinaryPrimitives.ReadUInt16LittleEndian(entry[6..]),
                    BinaryPrimitives.ReadUInt32LittleEndian(entry[8..]) * (long)SectorSize);
                if (start == 0 || start >= stream.Length || !starts.Add(start))
                    continue;
                images.Add((entry[0] == 0x88, kind, new Extent(start / _blockSize, Math.Min(stream.Length - start, BootSize(kind, sectors, start)))));
            }
            if (images.Count == 0)
                return [];
            var nodes = new List<Node> { new() { Path = "[BOOT]", IsFolder = true } };
            for (var i = 0; i < images.Count; i++)
            {
                var (bootable, kind, extent) = images[i];
                var type = kind switch { 0 => "NoEmul", 1 => "1.2M", 2 => "1.44M", 3 => "2.88M", 4 => "HardDisk", _ => $"{kind}" };
                var node = new Node { Path = $"[BOOT]/{(images.Count > 1 ? $"{i + 1}-" : "")}{(bootable ? "Boot" : "NotBoot")}-{type}.img" };
                node.Extents.Add(extent);
                nodes.Add(node);
            }
            return nodes;
        }

        /// <summary>
        /// The bytes of a boot image: a floppy's by its kind, a hard disk's by its partition table; without emulation the
        /// sectors the BIOS loads, or when that says nothing (0 or 1, as UEFI has it) up to what lies next on the disc.
        /// </summary>
        private long BootSize(int kind, int sectors, long start)
        {
            switch (kind)
            {
                case 1:
                    return 1200 * 1024;
                case 2:
                    return 1440 * 1024;
                case 3:
                    return 2880 * 1024;
                case 4:
                    {
                        var table = DiskImagePartitions.ReadAt(stream, start, 512);
                        if (table.Length == 512 && table[510] == 0x55 && table[511] == 0xAA)
                        {
                            var end = 0L;
                            for (var i = 446; i < 510; i += 16)
                                end = Math.Max(end, (long)BinaryPrimitives.ReadUInt32LittleEndian(table.AsSpan(i + 8)) + BinaryPrimitives.ReadUInt32LittleEndian(table.AsSpan(i + 12)));
                            if (end > 0)
                                return end * 512;
                        }
                        break;
                    }
                case 0 when sectors <= 1:
                    {
                        var next = stream.Length;
                        foreach (var extent in _nodes.SelectMany(n => n.Extents))
                        {
                            if (extent.Size > 0 && extent.Block * _blockSize > start)
                                next = Math.Min(next, extent.Block * _blockSize);
                        }
                        foreach (var folder in _visited)
                        {
                            if (folder * _blockSize > start)
                                next = Math.Min(next, folder * _blockSize);
                        }
                        return next - start;
                    }
            }
            return Math.Max(1, sectors) * 512L;
        }

        private static bool IsJoliet(byte[] descriptor)
        {
            var escape = descriptor.AsSpan(88, 32);
            return escape.IndexOf("%/@"u8) >= 0 || escape.IndexOf("%/C"u8) >= 0 || escape.IndexOf("%/E"u8) >= 0;
        }

        /// <summary>Rock Ridge is in use when the root's "." record starts its System Use area with "SP" BE EF.</summary>
        private void DetectRockRidge(Record root)
        {
            var bytes = ReadExtent(root.Block, Math.Min(root.Size, SectorSize));
            if (bytes.Length < 34 || bytes[0] < 34)
                return;
            var record = Record.Parse(bytes.AsSpan(0, bytes[0]), name);
            var su = record.SystemUse;
            if (su.Length >= 7 && su[0] == 'S' && su[1] == 'P' && su[4] == 0xBE && su[5] == 0xEF)
            {
                _rockRidge = true;
                _suspSkip = su[6];
            }
        }

        private void ReadDirectory(long block, long size, string parent, int depth)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (depth > MaxDepth)
                throw ArchiveSafety.Damaged(name, "the folders are nested too deeply");
            if (!_visited.Add(block))
                throw ArchiveSafety.Damaged(name, "its folders form a loop");
            if (size > MaxDirectorySize || (_directoryBytes += size) > MaxDirectoryBytes)
                throw ArchiveSafety.Damaged(name, "a folder listing is too large");

            var data = ReadExtent(block, size);
            List<Extent>? pending = null;
            var position = 0;
            while (position < data.Length)
            {
                var length = data[position];
                if (length == 0)
                {
                    position = (position / _blockSize + 1) * _blockSize; // the rest of the block is padding
                    continue;
                }
                if (length < 34 || position + length > data.Length)
                    throw ArchiveSafety.Damaged(name, "invalid directory record");
                var record = Record.Parse(data.AsSpan(position, length), name);
                position += length;
                if (record.IsSelfOrParent)
                    continue;
                if (record.UnitSize == 0 && record.Gap != 0 && (record.Flags & 0x02) == 0)
                    throw ArchiveSafety.Damaged(name, "an interleaved file has no unit size");

                var rr = _rockRidge ? RockRidge.Read(this, record.SystemUse[Math.Min(_suspSkip, record.SystemUse.Length)..]) : default;
                if (rr.Relocated || (record.Flags & 0x04) != 0)
                    continue; // shown where its CL entry points; associated (resource fork) files are left out

                var entryName = rr.Name ?? (_joliet ? JolietName(record.Name) : PlainName(record.Name));
                if (entryName.Length == 0)
                    throw ArchiveSafety.Damaged(name, "an entry has no name");
                var path = parent.Length == 0 ? entryName : parent + "/" + entryName;

                if (_nodes.Count >= ArchiveSafety.EntryLimit)
                    throw ArchiveSafety.TooManyEntries(name);
                if (rr.ChildBlock is { } moved)
                {
                    var child = ReadExtent(moved, Math.Min(_blockSize, SectorSize));
                    var self = child.Length >= 34 && child[0] >= 34 ? Record.Parse(child.AsSpan(0, child[0]), name) : throw ArchiveSafety.Damaged(name, "a moved folder is missing");
                    _nodes.Add(new Node { Path = path, IsFolder = true, Modified = record.Modified });
                    ReadDirectory(self.Block, self.Size, path, depth + 1);
                    continue;
                }
                if ((record.Flags & 0x02) != 0)
                {
                    _nodes.Add(new Node { Path = path, IsFolder = true, Modified = record.Modified });
                    ReadDirectory(record.Block, record.Size, path, depth + 1);
                    continue;
                }

                var extent = new Extent(record.Block, record.Size, record.UnitSize, record.UnitSize == 0 ? 0 : record.Gap);
                if (extent.Unit == 0 || extent.Size == 0)
                    CheckExtent(extent.Block, extent.Size);
                else
                    CheckExtent(extent.Block, extent.BlockOf(extent.Size - 1, _blockSize) - extent.Block + 1, blocks: true);
                (pending ??= []).Add(extent);
                if ((record.Flags & 0x80) != 0)
                    continue; // more extents of the same file follow
                var node = new Node { Path = path, IsLink = rr.IsLink, Modified = record.Modified };
                node.Extents.AddRange(pending);
                pending = null;
                _nodes.Add(node);
            }
            if (pending is not null)
                throw ArchiveSafety.Damaged(name, "a file's last extent is missing");
        }

        /// <param name="blocks">The size counts blocks instead of bytes.</param>
        private void CheckExtent(long block, long size, bool blocks = false)
        {
            if (block * _blockSize + (blocks ? size * _blockSize : size) > stream.Length)
                throw ArchiveSafety.Damaged(name, "a file lies beyond the end of the image");
        }

        public byte[] ReadExtent(long block, long size)
        {
            CheckExtent(block, size);
            var bytes = new byte[size];
            stream.Position = block * _blockSize;
            stream.ReadExactly(bytes);
            return bytes;
        }

        public string Name => name;
    }

    /// <summary>The fields of one directory record Filee uses.</summary>
    private readonly ref struct Record
    {
        public long Block { get; init; }
        public long Size { get; init; }
        public byte Flags { get; init; }
        public byte UnitSize { get; init; }
        public byte Gap { get; init; }
        public ReadOnlySpan<byte> Name { get; init; }
        public ReadOnlySpan<byte> SystemUse { get; init; }
        public DateTime? Modified { get; init; }

        public bool IsSelfOrParent => Name.Length == 1 && Name[0] is 0 or 1;

        public static Record Parse(ReadOnlySpan<byte> record, string archiveName)
        {
            int nameLength = record[32];
            if (33 + nameLength > record.Length)
                throw ArchiveSafety.Damaged(archiveName, "invalid directory record");
            var systemUse = 33 + nameLength + (nameLength % 2 == 0 ? 1 : 0);
            return new Record
            {
                Block = BinaryPrimitives.ReadUInt32LittleEndian(record[2..]),
                Size = BinaryPrimitives.ReadUInt32LittleEndian(record[10..]),
                Modified = Date(record.Slice(18, 7)),
                Flags = record[25],
                UnitSize = record[26],
                Gap = record[27],
                Name = record.Slice(33, nameLength),
                SystemUse = systemUse < record.Length ? record[systemUse..] : [],
            };
        }

        /// <summary>Years since 1900, month, day, hour, minute, second, offset from UTC in 15-minute steps.</summary>
        private static DateTime? Date(ReadOnlySpan<byte> date)
        {
            int year = 1900 + date[0], month = date[1], day = date[2], hour = date[3], minute = date[4], second = date[5];
            if (month is < 1 or > 12 || day < 1 || day > DateTime.DaysInMonth(year, month) || hour > 23 || minute > 59 || second > 59)
                return null;
            var offset = TimeSpan.FromMinutes((sbyte)date[6] * 15);
            if (offset.Duration() > TimeSpan.FromHours(14))
                offset = TimeSpan.Zero;
            return new DateTimeOffset(year, month, day, hour, minute, second, offset).LocalDateTime;
        }
    }

    /// <summary>"README.TXT;1" → "README.TXT", "FOLDER." → "FOLDER".</summary>
    private static string PlainName(ReadOnlySpan<byte> raw)
    {
        var text = Encoding.Latin1.GetString(raw);
        var version = text.LastIndexOf(';');
        if (version > 0)
            text = text[..version];
        return text.TrimEnd('.');
    }

    private static string JolietName(ReadOnlySpan<byte> raw)
    {
        var text = Encoding.BigEndianUnicode.GetString(raw[..(raw.Length & ~1)]);
        var version = text.LastIndexOf(';');
        if (version > 0 && text[(version + 1)..].All(char.IsAsciiDigit))
            text = text[..version];
        return text;
    }

    /// <summary>What the Rock Ridge entries of one record say.</summary>
    private readonly record struct RockRidge(string? Name, bool IsLink, bool Relocated, long? ChildBlock)
    {
        public static RockRidge Read(Walker walker, ReadOnlySpan<byte> area)
        {
            StringBuilder? name = null;
            bool link = false, relocated = false;
            long? child = null;
            var continuations = 0;
            var current = area.ToArray();
            while (current is not null)
            {
                byte[]? next = null;
                var i = 0;
                while (i + 4 <= current.Length)
                {
                    int length = current[i + 2];
                    if (length < 4 || i + length > current.Length)
                        break;
                    var entry = current.AsSpan(i, length);
                    switch ((char)entry[0], (char)entry[1])
                    {
                        case ('N', 'M') when length >= 5 && (entry[4] & 0x06) == 0:
                            (name ??= new StringBuilder()).Append(Encoding.UTF8.GetString(entry[5..]));
                            break;
                        case ('P', 'X') when length >= 12:
                            link |= (BinaryPrimitives.ReadUInt32LittleEndian(entry[4..]) & 0xF000) == 0xA000;
                            break;
                        case ('S', 'L'):
                            link = true;
                            break;
                        case ('R', 'E'):
                            relocated = true;
                            break;
                        case ('C', 'L') when length >= 12:
                            child = BinaryPrimitives.ReadUInt32LittleEndian(entry[4..]);
                            break;
                        case ('C', 'E') when length >= 28:
                            {
                                if (++continuations > MaxContinuations)
                                    throw ArchiveSafety.Damaged(walker.Name, "Rock Ridge continuation entries loop");
                                var block = BinaryPrimitives.ReadUInt32LittleEndian(entry[4..]);
                                var offset = BinaryPrimitives.ReadUInt32LittleEndian(entry[12..]);
                                var size = BinaryPrimitives.ReadUInt32LittleEndian(entry[20..]);
                                if (size > SectorSize || offset >= SectorSize)
                                    throw ArchiveSafety.Damaged(walker.Name, "invalid Rock Ridge continuation entry");
                                var bytes = walker.ReadExtent(block, SectorSize);
                                next = bytes.AsSpan((int)offset, (int)Math.Min(size, SectorSize - offset)).ToArray();
                                break;
                            }
                        case ('S', 'T'):
                            i = current.Length;
                            continue;
                    }
                    i += length;
                }
                current = next;
            }
            var text = name?.ToString();
            return new RockRidge(string.IsNullOrEmpty(text) ? null : text, link, relocated, child);
        }
    }

    /// <summary>Reads a file's extents one after the other.</summary>
    private sealed class ExtentStream(Stream image, List<Extent> extents, int blockSize) : Stream
    {
        private int _index;
        private long _offset;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => extents.Sum(e => e.Size);

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            while (_index < extents.Count && _offset >= extents[_index].Size)
            {
                _index++;
                _offset = 0;
            }
            if (_index == extents.Count || buffer.Length == 0)
                return 0;
            var extent = extents[_index];
            image.Position = extent.BlockOf(_offset, blockSize) * blockSize + _offset % blockSize;
            var read = image.Read(buffer[..(int)Math.Min(buffer.Length, extent.RunFrom(_offset, blockSize))]);
            if (read == 0)
                throw new EndOfStreamException("The image ends in the middle of a file.");
            _offset += read;
            return read;
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
