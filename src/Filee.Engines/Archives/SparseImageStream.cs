// An Android sparse image (.img, as factory images carry them and fastboot sends them) read as the disk it stands for.
// The layout is the public header of Android's libsparse, all little endian:
//
//   header: magic 0xED26FF3A u32, version u16 (1) and u16, size of this header u16 (28), size of a chunk's header u16
//     (12), block size u32 (a multiple of 4), blocks of the disk u32, chunks u32, checksum u32 (0: none; not compared)
//   chunk: type u16, reserved u16, blocks of the disk it covers u32, its bytes in the file with this header u32; then
//     0xCAC1 the blocks themselves, 0xCAC2 four bytes repeated, 0xCAC3 nothing (zeros), 0xCAC4 a CRC-32 (covers nothing)
//
// The chunks are listed and checked once; reading looks its chunk up, so nothing is unpacked first.

using System.Buffers.Binary;

namespace Filee.Engines.Archives;

/// <summary>The disk inside an Android sparse image.</summary>
internal sealed class SparseImageStream : Stream
{
    private const uint Magic = 0xED26FF3A;
    private const int HeaderSize = 28;
    private const int ChunkHeaderSize = 12;
    private const uint MaxBlockSize = 1 << 26;

    /// <summary>Where a chunk begins on the disk, and its data in the file (-1: <see cref="Fill"/> repeated).</summary>
    private readonly record struct Chunk(long Start, long Data, uint Fill);

    private readonly Stream _file;
    private readonly List<Chunk> _chunks = [];
    private readonly long _length;
    private long _position;

    private SparseImageStream(Stream file, string name, CancellationToken cancellationToken)
    {
        _file = file;
        var header = DiskImagePartitions.ReadAt(file, 0, HeaderSize);
        if (header.Length < HeaderSize)
            throw ArchiveSafety.Damaged(name, "the sparse image's header is cut short");
        var version = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(4));
        if (version != 1)
            throw new NotSupportedException($"version {version} of Android's sparse images");
        long at = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(8));
        int chunkHeader = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(10));
        var block = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(12));
        var blocks = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(16));
        var count = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(20));
        if (at < HeaderSize || chunkHeader < ChunkHeaderSize || block == 0 || block % 4 != 0 || block > MaxBlockSize
            || count > (file.Length - at) / chunkHeader)
            throw ArchiveSafety.Damaged(name, "the sparse image's header is out of range");
        _length = (long)block * blocks;

        long start = 0;
        for (uint i = 0; i < count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var chunk = DiskImagePartitions.ReadAt(file, at, ChunkHeaderSize + 4);
            if (chunk.Length < ChunkHeaderSize)
                throw ArchiveSafety.Damaged(name, "the sparse image is cut short");
            var type = BinaryPrimitives.ReadUInt16LittleEndian(chunk);
            var size = BinaryPrimitives.ReadUInt32LittleEndian(chunk.AsSpan(4)) * (long)block;
            var packed = BinaryPrimitives.ReadUInt32LittleEndian(chunk.AsSpan(8)) - (long)chunkHeader;
            var data = at + chunkHeader;
            var fits = type switch
            {
                0xCAC1 => packed == size,
                0xCAC2 or 0xCAC4 => packed == 4,
                0xCAC3 => packed == 0,
                _ => throw ArchiveSafety.Damaged(name, "the sparse image has a chunk of an unknown type"),
            };
            if (!fits || packed > file.Length - data || type != 0xCAC4 && size > _length - start)
                throw ArchiveSafety.Damaged(name, "a chunk of the sparse image is out of range");
            at = data + packed;
            if (type == 0xCAC4 || size == 0)
                continue;
            var fill = type == 0xCAC2 ? BinaryPrimitives.ReadUInt32LittleEndian(DiskImagePartitions.ReadAt(file, data, 4)) : 0;
            _chunks.Add(new Chunk(start, type == 0xCAC1 ? data : -1, fill));
            start += size;
        }
        if (start < _length)
            _chunks.Add(new Chunk(start, -1, 0));
    }

    /// <summary>The disk in <paramref name="file"/>, which stays open, or null when it is no sparse image.</summary>
    public static SparseImageStream? Open(Stream file, string name, CancellationToken cancellationToken)
    {
        var magic = DiskImagePartitions.ReadAt(file, 0, 4);
        return magic.Length == 4 && BinaryPrimitives.ReadUInt32LittleEndian(magic) == Magic ? new SparseImageStream(file, name, cancellationToken) : null;
    }

    public override bool CanRead => true;
    public override bool CanSeek => true;
    public override bool CanWrite => false;
    public override long Length => _length;

    public override long Position
    {
        get => _position;
        set => _position = value >= 0 ? value : throw new ArgumentOutOfRangeException(nameof(value));
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        if (_position >= _length || buffer.Length == 0)
            return 0;
        var index = Find(_position);
        var chunk = _chunks[index];
        var end = index + 1 < _chunks.Count ? _chunks[index + 1].Start : _length;
        var wanted = buffer[..(int)Math.Min(buffer.Length, end - _position)];
        if (chunk.Data >= 0)
        {
            _file.Position = chunk.Data + (_position - chunk.Start);
            _file.ReadExactly(wanted);
        }
        else if (chunk.Fill == 0)
        {
            wanted.Clear();
        }
        else
        {
            // Chunks start at whole blocks, which are multiples of four bytes.
            for (var i = 0; i < wanted.Length; i++)
                wanted[i] = (byte)(chunk.Fill >> (int)(((_position + i) & 3) * 8));
        }
        _position += wanted.Length;
        return wanted.Length;
    }

    /// <summary>The last chunk that starts at or before <paramref name="position"/>.</summary>
    private int Find(long position)
    {
        int low = 0, high = _chunks.Count - 1;
        while (low < high)
        {
            var middle = (low + high + 1) / 2;
            if (_chunks[middle].Start <= position)
                low = middle;
            else
                high = middle - 1;
        }
        return low;
    }

    public override long Seek(long offset, SeekOrigin origin) => Position = origin switch
    {
        SeekOrigin.Begin => offset,
        SeekOrigin.Current => _position + offset,
        _ => _length + offset,
    };

    public override void Flush() { }
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
