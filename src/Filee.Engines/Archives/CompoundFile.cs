// Read-only OLE Compound File (CFB v3/v4) reader over a FileStream, used to inspect Windows Installer (.msi) packages
// without loading multi-gigabyte installers into memory. Follows MS-CFB: header, DIFAT, FAT, root storage directory
// tree, and mini-FAT / mini-stream for streams below the 4096-byte cutoff.

using System.Buffers.Binary;
using System.Text;
using Filee.Core.Conversion;

namespace Filee.Engines.Archives;

/// <summary>A stream in the root storage of an OLE compound file.</summary>
internal sealed record CompoundStreamEntry(string Name, long Size, uint StartSector, bool IsMini);

/// <summary>Streams the root storage entries of an OLE compound file without buffering the whole file.</summary>
internal sealed class CompoundFile : IDisposable
{
    private static readonly byte[] Signature = [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1];

    private const uint MaxRegSect = 0xFFFFFFFA;
    private const uint EndOfChain = 0xFFFFFFFE;
    private const uint FreeSect = 0xFFFFFFFF;
    private const uint NoStream = 0xFFFFFFFF;
    private const int HeaderSize = 512;
    private const int DirectoryEntrySize = 128;
    private const long MaxDirectoryBytes = 128L * 1024 * 1024;
    private const long MaxMiniFatBytes = 64L * 1024 * 1024;

    /// <summary>Default cap when reading a stream fully into memory (database tables).</summary>
    public const long DefaultMaxMemoryBytes = 256L * 1024 * 1024;

    private readonly FileStream _stream;
    private readonly string _fileName;
    private readonly int _sectorSize;
    private readonly int _miniSectorSize;
    private readonly long _maxSectors;
    private readonly uint[] _fat;
    private readonly uint _firstMiniFatSector;
    private readonly uint _miniFatSectorCount;
    private readonly uint _miniStreamStart;
    private readonly long _miniStreamSize;
    private readonly Dictionary<string, CompoundStreamEntry> _byName;

    private uint[]? _miniFat;
    private uint[]? _miniStreamSectors;

    /// <summary>All streams directly under the root storage (sub-storages are ignored).</summary>
    public IReadOnlyList<CompoundStreamEntry> Streams { get; }

    private CompoundFile(
        FileStream stream,
        string fileName,
        int sectorSize,
        int miniSectorSize,
        long maxSectors,
        uint[] fat,
        uint firstMiniFatSector,
        uint miniFatSectorCount,
        uint miniStreamStart,
        long miniStreamSize,
        List<CompoundStreamEntry> streams)
    {
        _stream = stream;
        _fileName = fileName;
        _sectorSize = sectorSize;
        _miniSectorSize = miniSectorSize;
        _maxSectors = maxSectors;
        _fat = fat;
        _firstMiniFatSector = firstMiniFatSector;
        _miniFatSectorCount = miniFatSectorCount;
        _miniStreamStart = miniStreamStart;
        _miniStreamSize = miniStreamSize;
        Streams = streams;
        _byName = new Dictionary<string, CompoundStreamEntry>(StringComparer.Ordinal);
        foreach (var entry in streams)
            _byName.TryAdd(entry.Name, entry);
    }

    /// <summary>Opens an OLE compound file for reading.</summary>
    public static CompoundFile Open(string path)
    {
        var fileName = Path.GetFileName(path);
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
        try
        {
            return Parse(stream, fileName);
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    /// <summary>Finds a root stream by its exact (raw) CFB directory name, or null.</summary>
    public CompoundStreamEntry? FindStream(string name) => _byName.GetValueOrDefault(name);

    /// <summary>Reads a stream fully into memory, refusing streams larger than <paramref name="maxBytes"/>.</summary>
    public byte[] ReadBytes(CompoundStreamEntry entry, long maxBytes = DefaultMaxMemoryBytes, CancellationToken cancellationToken = default)
    {
        if (entry.Size < 0 || entry.Size > maxBytes || entry.Size > Array.MaxLength)
            throw Damaged(_fileName, $"stream '{entry.Name}' exceeds the {ArchiveSafety.FormatSize(maxBytes)} limit");
        if (entry.Size == 0)
            return [];
        var available = entry.IsMini ? Math.Min(_miniStreamSize, _stream.Length) : _stream.Length;
        if (entry.Size > available)
            throw Damaged(_fileName, $"stream '{entry.Name}' exceeds compound file length");
        var data = new byte[entry.Size];
        using var buffer = new MemoryStream(data, writable: true);
        CopyTo(entry, buffer, maxBytes, cancellationToken);
        return data;
    }

    /// <summary>Copies a stream sector-by-sector to <paramref name="destination"/>, enforcing <paramref name="maxBytes"/>.</summary>
    public long CopyTo(CompoundStreamEntry entry, Stream destination, long maxBytes, CancellationToken cancellationToken = default)
    {
        if (entry.Size < 0 || entry.Size > maxBytes)
            throw Damaged(_fileName, $"stream '{entry.Name}' exceeds the {ArchiveSafety.FormatSize(maxBytes)} limit");
        if (entry.Size == 0)
            return 0;

        if (entry.IsMini)
            return CopyMiniStream(entry, destination, cancellationToken);
        return CopyRegularStream(entry, destination, cancellationToken);
    }

    public void Dispose() => _stream.Dispose();

    private long CopyRegularStream(CompoundStreamEntry entry, Stream destination, CancellationToken cancellationToken)
    {
        var buffer = new byte[_sectorSize];
        var visited = new HashSet<uint>();
        var sector = entry.StartSector;
        var remaining = entry.Size;
        long written = 0;

        while (remaining > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (sector == EndOfChain)
                throw Damaged(_fileName, $"stream '{entry.Name}' is truncated");
            if (sector >= MaxRegSect || sector >= _maxSectors || sector >= _fat.Length)
                throw Damaged(_fileName, $"sector {sector} out of range");
            if (!visited.Add(sector) || visited.Count > _fat.Length)
                throw Damaged(_fileName, "circular FAT sector chain");

            var toRead = (int)Math.Min(_sectorSize, remaining);
            ReadSectorBytes(_stream, _sectorSize, sector, buffer.AsSpan(0, toRead), _fileName);
            destination.Write(buffer, 0, toRead);
            remaining -= toRead;
            written += toRead;
            sector = _fat[sector];
        }
        return written;
    }

    private long CopyMiniStream(CompoundStreamEntry entry, Stream destination, CancellationToken cancellationToken)
    {
        EnsureMiniStream();
        var miniFat = _miniFat!;
        var miniStreamSectors = _miniStreamSectors!;
        var buffer = new byte[_miniSectorSize];
        var visited = new HashSet<uint>();
        var miniSector = entry.StartSector;
        var remaining = entry.Size;
        long written = 0;

        while (remaining > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (miniSector == EndOfChain)
                throw Damaged(_fileName, $"mini-stream '{entry.Name}' is truncated");
            if (miniSector >= MaxRegSect || miniSector >= miniFat.Length)
                throw Damaged(_fileName, $"mini-sector {miniSector} out of range");
            if (!visited.Add(miniSector) || visited.Count > miniFat.Length)
                throw Damaged(_fileName, "circular mini-FAT chain");

            var toRead = (int)Math.Min(_miniSectorSize, remaining);
            var miniOffset = (long)miniSector * _miniSectorSize;
            if (miniOffset + toRead > _miniStreamSize)
                throw Damaged(_fileName, $"mini-sector {miniSector} exceeds root mini-stream");

            var copied = 0;
            while (copied < toRead)
            {
                var pos = miniOffset + copied;
                var sectorIndex = (int)(pos / _sectorSize);
                var inSector = (int)(pos % _sectorSize);
                if (sectorIndex < 0 || sectorIndex >= miniStreamSectors.Length)
                    throw Damaged(_fileName, "mini-stream sector out of range");
                var chunk = Math.Min(toRead - copied, _sectorSize - inSector);
                ReadAt(_stream, (long)(miniStreamSectors[sectorIndex] + 1) * _sectorSize + inSector, buffer.AsSpan(copied, chunk), _fileName);
                copied += chunk;
            }

            destination.Write(buffer, 0, toRead);
            remaining -= toRead;
            written += toRead;
            miniSector = miniFat[miniSector];
        }
        return written;
    }

    private void EnsureMiniStream()
    {
        if (_miniFat is not null && _miniStreamSectors is not null)
            return;
        if (_firstMiniFatSector is EndOfChain or FreeSect || _miniFatSectorCount == 0 || _miniStreamStart is EndOfChain or FreeSect)
            throw Damaged(_fileName, "missing mini-FAT or mini-stream");

        var miniFatBytes = ReadChainBytes(_stream, _sectorSize, _maxSectors, _fat, _firstMiniFatSector, MaxMiniFatBytes, _fileName);
        var miniFat = new uint[miniFatBytes.Length / 4];
        for (var i = 0; i < miniFat.Length; i++)
            miniFat[i] = BinaryPrimitives.ReadUInt32LittleEndian(miniFatBytes.AsSpan(i * 4));

        var sectors = CollectChain(_fat, _maxSectors, _miniStreamStart, _fileName);
        _miniFat = miniFat;
        _miniStreamSectors = sectors;
    }

    private static CompoundFile Parse(FileStream stream, string fileName)
    {
        var fileLength = stream.Length;
        if (fileLength < HeaderSize)
            throw Damaged(fileName, "not an OLE compound file");

        var header = new byte[HeaderSize];
        ReadAt(stream, 0, header, fileName);
        if (!header.AsSpan(0, 8).SequenceEqual(Signature))
            throw Damaged(fileName, "not an OLE compound file");

        var majorVersion = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(26));
        var byteOrder = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(28));
        var sectorShift = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(30));
        var miniSectorShift = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(32));
        if (byteOrder != 0xFFFE)
            throw Damaged(fileName, "unsupported compound file byte order");
        if ((majorVersion == 3 && sectorShift != 9) || (majorVersion == 4 && sectorShift != 12) || majorVersion is not (3 or 4))
            throw Damaged(fileName, $"unsupported compound file version {majorVersion}");

        var sectorSize = 1 << sectorShift;
        if (fileLength < sectorSize || miniSectorShift is < 1 or > 12)
            throw Damaged(fileName, "invalid compound file sector geometry");
        var miniSectorSize = 1 << miniSectorShift;
        if (miniSectorSize > sectorSize)
            throw Damaged(fileName, "mini-sector size exceeds sector size");

        var maxSectors = (fileLength - 1) / sectorSize;
        var entriesPerSector = sectorSize / 4;
        var maxFatSectors = Math.Min(maxSectors, maxSectors / entriesPerSector + 1);
        var fatSectorCount = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(44));
        var firstDirSector = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(48));
        var miniStreamCutoff = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(56));
        var firstMiniFatSector = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(60));
        var miniFatSectorCount = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(64));
        var firstDifatSector = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(68));

        if (fatSectorCount == 0 || fatSectorCount > maxFatSectors)
            throw Damaged(fileName, "invalid FAT sector count");

        // Collect FAT sector numbers from the 109 header slots, then any chained DIFAT sectors.
        var fatSectors = new List<uint>((int)Math.Min(fatSectorCount, 1024));
        for (var i = 0; i < 109 && fatSectors.Count < fatSectorCount; i++)
        {
            var s = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(76 + i * 4));
            if (s == FreeSect)
                continue;
            if (s >= MaxRegSect || s >= maxSectors)
                throw Damaged(fileName, $"FAT sector {s} out of range");
            fatSectors.Add(s);
        }

        var difatVisited = new HashSet<uint>();
        var difat = firstDifatSector;
        var difatBuffer = new byte[sectorSize];
        var entriesPerDifat = entriesPerSector - 1;
        while (difat is not (EndOfChain or FreeSect) && fatSectors.Count < fatSectorCount)
        {
            if (difat >= MaxRegSect || difat >= maxSectors)
                throw Damaged(fileName, $"DIFAT sector {difat} out of range");
            if (!difatVisited.Add(difat) || difatVisited.Count > maxSectors)
                throw Damaged(fileName, "circular DIFAT sector chain");

            ReadSectorBytes(stream, sectorSize, difat, difatBuffer, fileName);
            for (var i = 0; i < entriesPerDifat && fatSectors.Count < fatSectorCount; i++)
            {
                var s = BinaryPrimitives.ReadUInt32LittleEndian(difatBuffer.AsSpan(i * 4));
                if (s == FreeSect)
                    continue;
                if (s >= MaxRegSect || s >= maxSectors)
                    throw Damaged(fileName, $"FAT sector {s} out of range");
                fatSectors.Add(s);
            }
            difat = BinaryPrimitives.ReadUInt32LittleEndian(difatBuffer.AsSpan(entriesPerDifat * 4));
        }

        if (fatSectors.Count == 0)
            throw Damaged(fileName, "empty FAT");

        var fat = new uint[(long)fatSectors.Count * entriesPerSector];
        var sectorBuffer = new byte[sectorSize];
        for (var i = 0; i < fatSectors.Count; i++)
        {
            ReadSectorBytes(stream, sectorSize, fatSectors[i], sectorBuffer, fileName);
            var baseIndex = i * entriesPerSector;
            for (var j = 0; j < entriesPerSector; j++)
                fat[baseIndex + j] = BinaryPrimitives.ReadUInt32LittleEndian(sectorBuffer.AsSpan(j * 4));
        }

        var directory = ReadChainBytes(stream, sectorSize, maxSectors, fat, firstDirSector, MaxDirectoryBytes, fileName);
        if (directory.Length < DirectoryEntrySize)
            throw Damaged(fileName, "empty directory");

        var root = directory.AsSpan(0, DirectoryEntrySize);
        if (root[66] != 5)
            throw Damaged(fileName, "missing root directory entry");

        var rootChild = BinaryPrimitives.ReadUInt32LittleEndian(root[76..]);
        var miniStreamStart = BinaryPrimitives.ReadUInt32LittleEndian(root[116..]);
        var miniStreamSize = ReadEntrySize(root, majorVersion, fileName);

        // Traverse only the root storage's red-black sibling tree so embedded sub-storages are ignored.
        var entryCount = directory.Length / DirectoryEntrySize;
        var streams = new List<CompoundStreamEntry>();
        if (rootChild != NoStream)
        {
            var stack = new Stack<uint>();
            var seen = new HashSet<uint>();
            stack.Push(rootChild);
            while (stack.Count > 0)
            {
                var id = stack.Pop();
                if (id == NoStream)
                    continue;
                if (id >= entryCount)
                    throw Damaged(fileName, $"directory entry {id} out of range");
                if (!seen.Add(id))
                    throw Damaged(fileName, "circular directory tree");

                var entry = directory.AsSpan((int)id * DirectoryEntrySize, DirectoryEntrySize);
                var left = BinaryPrimitives.ReadUInt32LittleEndian(entry[68..]);
                var right = BinaryPrimitives.ReadUInt32LittleEndian(entry[72..]);
                if (left != NoStream)
                    stack.Push(left);
                if (right != NoStream)
                    stack.Push(right);

                if (entry[66] != 2) // 2 = stream; 1 = sub-storage, 0 = empty
                    continue;

                var nameByteLength = BinaryPrimitives.ReadUInt16LittleEndian(entry[64..]);
                if (nameByteLength > 64 || (nameByteLength & 1) != 0)
                    throw Damaged(fileName, "invalid directory entry name length");
                var nameBytes = nameByteLength >= 2 ? nameByteLength - 2 : 0;
                var name = Encoding.Unicode.GetString(entry[..nameBytes]);
                var startSector = BinaryPrimitives.ReadUInt32LittleEndian(entry[116..]);
                var size = ReadEntrySize(entry, majorVersion, fileName);
                var isMini = size > 0 && size < miniStreamCutoff;
                streams.Add(new CompoundStreamEntry(name, size, startSector, isMini));
            }
        }

        return new CompoundFile(
            stream, fileName, sectorSize, miniSectorSize, maxSectors, fat,
            firstMiniFatSector, miniFatSectorCount, miniStreamStart, miniStreamSize, streams);
    }

    private static long ReadEntrySize(ReadOnlySpan<byte> entry, ushort majorVersion, string fileName)
    {
        if (majorVersion == 3)
            return BinaryPrimitives.ReadUInt32LittleEndian(entry[120..]);
        var size = BinaryPrimitives.ReadUInt64LittleEndian(entry[120..]);
        if (size > long.MaxValue)
            throw Damaged(fileName, "stream size overflow");
        return (long)size;
    }

    private static uint[] CollectChain(uint[] fat, long maxSectors, uint startSector, string fileName)
    {
        var sectors = new List<uint>();
        var visited = new HashSet<uint>();
        var sector = startSector;
        while (sector != EndOfChain)
        {
            if (sector >= MaxRegSect || sector >= maxSectors || sector >= fat.Length)
                throw Damaged(fileName, $"sector {sector} out of range");
            if (!visited.Add(sector) || visited.Count > fat.Length)
                throw Damaged(fileName, "circular FAT sector chain");
            sectors.Add(sector);
            sector = fat[sector];
        }
        return [.. sectors];
    }

    private static byte[] ReadChainBytes(FileStream stream, int sectorSize, long maxSectors, uint[] fat, uint startSector, long maxBytes, string fileName)
    {
        var sectors = CollectChain(fat, maxSectors, startSector, fileName);
        if ((long)sectors.Length * sectorSize > maxBytes)
            throw Damaged(fileName, $"compound file table exceeds {ArchiveSafety.FormatSize(maxBytes)}");
        var bytes = new byte[sectors.Length * sectorSize];
        for (var i = 0; i < sectors.Length; i++)
            ReadSectorBytes(stream, sectorSize, sectors[i], bytes.AsSpan(i * sectorSize, sectorSize), fileName);
        return bytes;
    }

    private static void ReadSectorBytes(FileStream stream, int sectorSize, uint sector, Span<byte> destination, string fileName) =>
        ReadAt(stream, (long)(sector + 1) * sectorSize, destination, fileName);

    private static void ReadAt(FileStream stream, long offset, Span<byte> destination, string fileName)
    {
        if (offset < 0 || offset + destination.Length > stream.Length)
            throw Damaged(fileName, "unexpected end of compound file");
        stream.Position = offset;
        if (stream.ReadAtLeast(destination, destination.Length, throwOnEndOfStream: false) < destination.Length)
            throw Damaged(fileName, "unexpected end of compound file");
    }

    internal static ConversionRefusedException Damaged(string fileName, string detail) =>
        new("error.conversion_failed", ArchiveSafety.Damaged(fileName, detail).Message);
}
