// Reads ARJ archives, written from the ARJ technical documentation; Filee's reader is its own. The archive is a main
// header, one local header per entry each followed by its compressed data, and an empty header at the end. Every
// header is:
//
//   0x60 0xEA, basic header size u16 (0 ends the archive, at most 2600), the basic header, its CRC-32, then extended
//   headers (size u16, data, CRC-32) until a size of 0
//
// Basic header (little endian): its fixed part's size u8 (30 or more), archiver version u8, minimum version u8, host OS
// u8, flags u8 (0x01 password, 0x02 names in the Windows code page (main header), 0x04 continued in the next volume (in
// the main header: another volume follows), 0x08 continued from the previous one, 0x10 "/" as the path separator), method u8, file type u8 (0 binary, 1 text, 2 the main header's comment type, 3 folder, 4 volume
// label, 5 chapter label), reserved u8, DOS time u32, packed size u32, original size u32, CRC-32 of the data u32,
// file spec position u16, access mode u16, two chapter bytes; then the name and the comment, each ending in a zero
// byte. Names are in the DOS code page.
//
// An archive in volumes is NAME.ARJ, NAME.A01, NAME.A02 … up to .A99, each an archive of its own. A file cut at the end of
// a volume has a header in every volume it reaches into; each part is compressed on its own and has its own sizes and
// CRC, and a part that is not the first says where in the file it belongs (u32 at the end of a fixed part of 34 bytes).
//
// Methods: 0 stored; 1 to 3 the static Huffman LZSS that LHA's -lh7- uses too (LzhDecoder, 26 KB dictionary within a
// 64 KB window); 4 "fastest": a bit stream (most significant first) of items, each a length code then a literal byte or
// a position. The length code is a run of n 1 bits (at most 7) ended by a 0 (not after the 7th), then n bits: value
// 2^n − 1 + those bits. 0 is a literal (8 bits follow); otherwise the match is value + 2 bytes long and its position
// is read the same way with runs of up to 4 and 9 + n bits (value 2^(9+n) − 512 + those bits), the distance being
// position + 1. Passwords and other methods are refused.

using System.Buffers.Binary;

namespace Filee.Engines.Archives;

/// <summary>Unpacks ARJ archives.</summary>
internal static class ArjReader
{
    private const int MaxBasicHeader = 2600;
    private const int MaxExtendedHeaders = 64;

    private const int MaxVolumes = 100;

    /// <summary>A file's data in one volume.</summary>
    private sealed record Part(FileStream Volume, long Offset, int Method, long PackedSize, long Size, uint Crc);

    private sealed class Entry(string name, bool isFolder, DateTime? modified)
    {
        public string Name { get; } = name;
        public bool IsFolder { get; } = isFolder;
        public DateTime? Modified { get; } = modified;
        public List<Part> Parts { get; } = [];
        public long Size => Parts.Sum(p => p.Size);

        /// <summary>The file goes on in the next volume.</summary>
        public bool GoesOn { get; set; }
    }

    public static void Extract(string archive, string folder, CancellationToken cancellationToken)
    {
        var volumes = new List<FileStream>();
        try
        {
            Extract(archive, volumes, folder, cancellationToken);
        }
        finally
        {
            foreach (var volume in volumes)
                volume.Dispose();
        }
    }

    private static void Extract(string archive, List<FileStream> volumes, string folder, CancellationToken cancellationToken)
    {
        var name = Path.GetFileName(archive);
        var entries = new List<Entry>();
        volumes.Add(Open(archive));
        while (ReadEntries(volumes[^1], entries, name, cancellationToken) || entries.Count > 0 && entries[^1].GoesOn)
        {
            var next = $"{Path.GetFileNameWithoutExtension(name)}.a{volumes.Count:00}";
            if (volumes.Count == MaxVolumes || CabReader.FindBeside(Path.GetDirectoryName(Path.GetFullPath(archive))!, next) is not { } path)
                throw ArchiveSafety.Damaged(name, $"its next volume {next} is missing");
            volumes.Add(Open(path));
        }
        var length = volumes.Sum(v => v.Length);
        ArchiveSafety.CheckListing([.. entries.Select(e => new ArchiveItem(e.Name, e.IsFolder, e.IsFolder ? 0 : e.Size))],
            name, length, folder);
        if (entries.SelectMany(e => e.Parts).FirstOrDefault(p => p.Method > 4) is { } unknown)
            throw new NotSupportedException($"the ARJ method {unknown.Method}");

        using var writer = new EntryWriter(folder, new UnpackBudget(name, length, folder), cancellationToken);
        foreach (var entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (entry.IsFolder)
            {
                writer.AddFolder(entry.Name, entry.Modified);
                continue;
            }
            if (entry.Parts.Count == 1)
            {
                using var data = Decoder(entry.Parts[0]);
                writer.AddFile(entry.Name, data, entry.Size, entry.Parts[0].Crc, entry.Modified);
                continue;
            }
            using var parts = new PartsStream(entry, name);
            writer.AddFile(entry.Name, parts, entry.Size, null, entry.Modified);
        }
        writer.Finish();
    }

    private static FileStream Open(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);

    private static Stream Decoder(Part part)
    {
        part.Volume.Position = part.Offset;
        var packed = new BoundedStream(part.Volume, part.PackedSize);
        return part.Method switch
        {
            0 => packed,
            4 => new ArjFastestDecoder(packed, part.Size),
            _ => new LzhDecoder(packed, 16, 17, 5, part.Size, 0),
        };
    }

    /// <summary>The parts of a file from several volumes, one after another, each with its size and CRC checked.</summary>
    private sealed class PartsStream(Entry entry, string archiveName) : ReadOnlyDecoderStream
    {
        private int _next;
        private Stream? _data;
        private Crc32 _crc = new();
        private long _left;

        public override int Read(Span<byte> buffer)
        {
            while (!buffer.IsEmpty)
            {
                if (_data is null)
                {
                    if (_next == entry.Parts.Count)
                        return 0;
                    _data = Decoder(entry.Parts[_next]);
                    _left = entry.Parts[_next++].Size;
                    _crc = new Crc32();
                }
                var read = _left == 0 ? 0 : _data.Read(buffer[..(int)Math.Min(buffer.Length, _left)]);
                if (read > 0)
                {
                    _crc.Append(buffer[..read]);
                    _left -= read;
                    return read;
                }
                if (_left > 0 || _crc.Value != entry.Parts[_next - 1].Crc)
                    throw ArchiveSafety.Damaged(archiveName, $"checksum error in {entry.Name}");
                _data.Dispose();
                _data = null;
            }
            return 0;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                _data?.Dispose();
            base.Dispose(disposing);
        }
    }

    /// <summary>Adds the entries of one volume to those of the volumes before it; true when another volume follows.</summary>
    private static bool ReadEntries(FileStream stream, List<Entry> entries, string archiveName, CancellationToken cancellationToken)
    {
        // A file the volume before ends in goes on with the first file of this one.
        var started = entries.Count > 0 && entries[^1].GoesOn ? entries[^1] : null;
        try
        {
            var main = ReadHeader(stream, archiveName, first: true)
                       ?? throw ArchiveSafety.Damaged(archiveName, "the ARJ main header is empty");
            var ansi = (main[4] & 0x02) != 0;
            while (ReadHeader(stream, archiveName, first: false) is { } header)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (entries.Count >= ArchiveSafety.EntryLimit)
                    throw ArchiveSafety.TooManyEntries(archiveName);
                var flags = header[4];
                var method = header[5];
                var type = header[6];
                long packed = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(12));
                long size = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(16));
                var offset = stream.Position;
                if (offset + packed > stream.Length)
                    throw ArchiveSafety.Damaged(archiveName, "the archive ends too early");
                stream.Position = offset + packed;
                if (type is 2 or 4 or 5)
                    continue; // comment, volume and chapter labels hold no file
                if (type > 5)
                    throw ArchiveSafety.Damaged(archiveName, "unknown ARJ entry type");
                if ((flags & 0x01) != 0)
                    throw ArchiveSafety.Encrypted(archiveName);
                var entryName = Name(header, ansi, archiveName);
                var part = new Part(stream, offset, method, packed, size, BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(20)));
                if (entries.Count > 0 && entries[^1].GoesOn && entries[^1] != started)
                    throw ArchiveSafety.Damaged(archiveName, $"{entries[^1].Name} should go on in the next volume");
                if ((flags & 0x08) != 0)
                {
                    if (started is null || started.Name != entryName || header[0] < 34
                        || BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(30)) != started.Size)
                        throw ArchiveSafety.Damaged(archiveName, $"the start of {entryName} is missing");
                    started.Parts.Add(part);
                    started.GoesOn = (flags & 0x04) != 0;
                    if (!started.GoesOn)
                        started = null;
                    continue;
                }
                if (started is not null)
                    throw ArchiveSafety.Damaged(archiveName, $"the rest of {started.Name} is missing");
                var time = AlzReader.FromDosTime(BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(8)));
                var entry = new Entry(entryName, type == 3, time) { GoesOn = (flags & 0x04) != 0 && type != 3 };
                if (type != 3)
                    entry.Parts.Add(part);
                entries.Add(entry);
            }
            return (main[4] & 0x04) != 0;
        }
        catch (EndOfStreamException)
        {
            throw ArchiveSafety.Damaged(archiveName, "the archive ends too early");
        }
    }

    /// <summary>
    /// Reads one header and its extended headers and checks their CRCs; returns the basic header, or null for the end
    /// of the archive.
    /// </summary>
    private static byte[]? ReadHeader(FileStream stream, string archiveName, bool first)
    {
        Span<byte> start = stackalloc byte[4];
        var read = stream.ReadAtLeast(start, 4, throwOnEndOfStream: false);
        if (read < 4 || start[0] != 0x60 || start[1] != 0xEA)
        {
            if (first)
                throw ArchiveSafety.NotAnArchive(archiveName);
            if (read == 0)
                return null; // no end header
            throw ArchiveSafety.Damaged(archiveName, "invalid ARJ header");
        }
        var size = BinaryPrimitives.ReadUInt16LittleEndian(start[2..]);
        if (size == 0)
            return null;
        if (size > MaxBasicHeader)
            throw ArchiveSafety.Damaged(archiveName, "invalid ARJ header size");
        var header = new byte[size];
        stream.ReadExactly(header);
        Span<byte> crc = stackalloc byte[4];
        stream.ReadExactly(crc);
        if (Crc32.Compute(header) != BinaryPrimitives.ReadUInt32LittleEndian(crc))
            throw ArchiveSafety.Damaged(archiveName, "ARJ header checksum error");
        if (header[0] < 30 || header[0] > size)
            throw ArchiveSafety.Damaged(archiveName, "invalid ARJ header");

        Span<byte> extendedSize = stackalloc byte[2];
        for (var count = 0; ; count++)
        {
            stream.ReadExactly(extendedSize);
            var length = BinaryPrimitives.ReadUInt16LittleEndian(extendedSize);
            if (length == 0)
                break;
            if (count >= MaxExtendedHeaders)
                throw ArchiveSafety.Damaged(archiveName, "invalid ARJ extended header");
            stream.Seek(length + 4L, SeekOrigin.Current);
        }
        return header;
    }

    /// <summary>
    /// The entry name: the zero-terminated bytes after the fixed part, in the DOS code page (the Windows one when the
    /// main header says so: ARJ32), or UTF-8 when they are valid UTF-8.
    /// </summary>
    private static string Name(byte[] header, bool ansi, string archiveName)
    {
        var bytes = header.AsSpan(header[0]);
        var end = bytes.IndexOf((byte)0);
        if (end < 0)
            throw ArchiveSafety.Damaged(archiveName, "invalid ARJ name");
        var name = ansi ? CabReader.DecodeName(bytes[..end]) : LibraryArchives.DecodeName(bytes[..end]);
        if (name.Trim('/', '\\').Length == 0)
            throw ArchiveSafety.Damaged(archiveName, "an entry has no name");
        return name;
    }
}

/// <summary>ARJ method 4 ("fastest") as a stream of the decoded bytes; see the comment at the top of ArjReader.</summary>
internal sealed class ArjFastestDecoder(Stream input, long size) : Stream
{
    private const int WindowSize = 1 << 15; // positions reach 2^13 + 2^12 + … − 512 + 2^13: under 16 KB

    private readonly MsbBitReader _bits = new(input);
    private readonly byte[] _window = new byte[WindowSize];
    private long _remaining = size;
    private int _position;
    private int _matchLength;
    private int _matchDistance;

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        var count = (int)Math.Min(buffer.Length, _remaining);
        for (var i = 0; i < count; i++)
        {
            if (_matchLength == 0)
            {
                var length = Code(0, 7);
                if (length == 0)
                {
                    buffer[i] = Put((byte)_bits.Read(8));
                    continue;
                }
                _matchLength = length + 2;
                _matchDistance = Code(9, 4) + 1; // before the first byte the window holds zeros
            }
            buffer[i] = Put(_window[(_position - _matchDistance) & (WindowSize - 1)]);
            _matchLength--;
        }
        _remaining -= count;
        return count;
    }

    /// <summary>A run of up to <paramref name="maxRun"/> 1 bits, then <paramref name="minBits"/> + run bits.</summary>
    private int Code(int minBits, int maxRun)
    {
        var run = 0;
        while (run < maxRun && _bits.Read(1) == 1)
            run++;
        var width = minBits + run;
        return (1 << width) - (1 << minBits) + (int)_bits.Read(width);
    }

    private byte Put(byte value)
    {
        _window[_position] = value;
        _position = (_position + 1) & (WindowSize - 1);
        return value;
    }

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
