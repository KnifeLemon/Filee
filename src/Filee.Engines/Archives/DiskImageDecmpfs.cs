// Files macOS keeps compressed on HFS+ and APFS volumes (its own programs, and apps from the App Store): the file's data
// is empty, its "com.apple.decmpfs" extended attribute says how the content is packed. Written from Apple's published
// kernel headers (sys/decmpfs.h) and what macOS writes.
//
//   Attribute (little endian): "fpmc" ('cmpf'), kind u32 at 4, size of the content u64 at 8, and from 16 on the packed
//     content itself for the odd kinds; for the even ones it lies in the file's resource fork in chunks of 64 KB.
//   Kinds: 1 the content as it is; 3 and 4 zlib; 7 and 8 LZVN; 9 and 10 stored; 11 and 12 LZFSE. A chunk that would not
//     shrink is stored behind one byte (low four bits set for zlib, 6 for LZVN, any but a block's "b" for LZFSE, any
//     for 9 and 10).
//   Resource fork of kind 4: the resource data's offset u32 at 0 (big endian); there its length u32 (big endian), then
//     (little endian) the number of chunks u32 and for each its offset, from that number on, and its length.
//   Resource fork of the others: offsets u32 from the fork's start, one more than there are chunks (the first is
//     the table's own size, the last the end of the last chunk).
//
// The content's size comes from the attribute and passes the listing's checks before anything is unpacked. Chunk
// offsets are read as they are needed, a packed chunk may not be larger than one stored whole, and every chunk must
// unpack to exactly its size.

using System.Buffers.Binary;
using System.IO.Compression;

namespace Filee.Engines.Archives;

/// <summary>Reads the content of a file macOS keeps compressed.</summary>
internal sealed class DiskImageDecmpfs : Stream
{
    public const string AttributeName = "com.apple.decmpfs";

    /// <summary>The most an attribute that holds its content may take: far over the 3,802 bytes macOS allows.</summary>
    public const int MaxAttribute = 1 << 20;

    private const int HeaderSize = 16;
    private const int ChunkSize = 65536;

    private enum Method
    {
        Stored,
        Zlib,
        Lzvn,
        Lzfse,
    }

    private readonly byte[] _attribute;
    private readonly Stream? _fork;
    private readonly string _name;
    private readonly uint _kind;
    private readonly Method _method;
    private readonly long _length;
    private readonly LzfseDecoder _lzfse = new();
    private byte[] _chunk = [];
    private byte[] _packed = [];
    private long _chunkNumber = -1;
    private long _position;
    private long _table = -1;

    /// <param name="fork">The file's resource fork (seekable), if it has one.</param>
    public DiskImageDecmpfs(byte[] attribute, Stream? fork, string archiveName)
    {
        _attribute = attribute;
        _fork = fork;
        _name = archiveName;
        _length = SizeOf(attribute, archiveName);
        _kind = BinaryPrimitives.ReadUInt32LittleEndian(attribute.AsSpan(4));
        _method = _kind switch
        {
            1 or 9 or 10 => Method.Stored,
            3 or 4 => Method.Zlib,
            7 or 8 => Method.Lzvn,
            _ => Method.Lzfse,
        };
    }

    private bool InFork => _kind % 2 == 0;

    private Exception Damaged(string detail) => ArchiveSafety.Damaged(_name, detail);

    /// <summary>The size of the content; throws for kinds Filee doesn't read.</summary>
    public static long SizeOf(ReadOnlySpan<byte> attribute, string archiveName)
    {
        if (attribute.Length < HeaderSize || !attribute[..4].SequenceEqual("fpmc"u8))
            throw ArchiveSafety.Damaged(archiveName, "a compressed file's header is invalid");
        var kind = BinaryPrimitives.ReadUInt32LittleEndian(attribute[4..]);
        if (kind is not (1 or 3 or 4 or (>= 7 and <= 12)))
            throw new NotSupportedException($"files macOS compressed with method {kind}");
        var size = BinaryPrimitives.ReadInt64LittleEndian(attribute[8..]);
        // zlib, the tightest of them, reaches 1:1032.
        if (size < 0 || kind % 2 != 0 && size > attribute.Length * 1100L)
            throw ArchiveSafety.Damaged(archiveName, "a compressed file's size is out of bounds");
        return size;
    }

    /// <summary>Unpacks chunk <paramref name="number"/> (the whole content when it lies in the attribute).</summary>
    private void Load(long number)
    {
        var size = InFork ? (int)Math.Min(ChunkSize, _length - number * ChunkSize) : (int)_length;
        if (_chunk.Length != size)
            _chunk = new byte[size];
        ReadOnlySpan<byte> packed;
        if (!InFork)
        {
            packed = _attribute.AsSpan(HeaderSize);
        }
        else
        {
            var (offset, length) = Place(number);
            if (length is <= 0 or > ChunkSize * 2)
                throw Damaged("a compressed file's chunk is out of bounds");
            if (_packed.Length < length)
                _packed = new byte[length];
            ReadFork(offset, _packed.AsSpan(0, (int)length));
            packed = _packed.AsSpan(0, (int)length);
        }
        try
        {
            Unpack(packed, _chunk);
        }
        catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException && !ex.Message.Contains(_name, StringComparison.Ordinal))
        {
            throw ArchiveSafety.Damaged(_name, "a compressed file's data is broken", ex);
        }
        _chunkNumber = number;
    }

    private void Unpack(ReadOnlySpan<byte> packed, Span<byte> content)
    {
        if (_kind == 1)
        {
            Stored(packed, content);
            return;
        }
        if (packed.Length == 0)
            throw new InvalidDataException("no data");
        var stored = _method switch
        {
            Method.Zlib => (packed[0] & 0x0F) == 0x0F,
            Method.Lzvn => packed[0] == 0x06,
            Method.Lzfse => packed[0] != (byte)'b',
            _ => true,
        };
        if (stored)
        {
            Stored(packed[1..], content);
        }
        else if (_method == Method.Zlib)
        {
            using var zlib = new ZLibStream(new MemoryStream(packed.ToArray(), writable: false), CompressionMode.Decompress);
            zlib.ReadExactly(content);
        }
        else if (_method == Method.Lzvn)
        {
            LzfseDecoder.DecodeLzvn(packed, content);
        }
        else if (_lzfse.Decode(packed, content) != content.Length)
        {
            throw new InvalidDataException("too short");
        }
    }

    private static void Stored(ReadOnlySpan<byte> packed, Span<byte> content)
    {
        if (packed.Length < content.Length)
            throw new InvalidDataException("too short");
        packed[..content.Length].CopyTo(content);
    }

    /// <summary>Where chunk <paramref name="number"/> lies in the resource fork.</summary>
    private (long Offset, long Length) Place(long number)
    {
        Span<byte> bytes = stackalloc byte[8];
        var chunks = (_length + ChunkSize - 1) / ChunkSize;
        if (_kind == 4)
        {
            if (_table < 0)
            {
                ReadFork(0, bytes[..4]);
                var data = BinaryPrimitives.ReadUInt32BigEndian(bytes);
                ReadFork(data + 4L, bytes[..4]);
                if (BinaryPrimitives.ReadUInt32LittleEndian(bytes) < chunks)
                    throw Damaged("a compressed file has too few chunks");
                _table = data + 4L;
            }
            ReadFork(_table + 4 + number * 8, bytes);
            return (_table + BinaryPrimitives.ReadUInt32LittleEndian(bytes), BinaryPrimitives.ReadUInt32LittleEndian(bytes[4..]));
        }
        if (_table < 0)
        {
            ReadFork(0, bytes[..4]);
            if (BinaryPrimitives.ReadUInt32LittleEndian(bytes) / 4 < chunks + 1)
                throw Damaged("a compressed file has too few chunks");
            _table = 0;
        }
        ReadFork(number * 4, bytes);
        long start = BinaryPrimitives.ReadUInt32LittleEndian(bytes);
        return (start, BinaryPrimitives.ReadUInt32LittleEndian(bytes[4..]) - start);
    }

    private void ReadFork(long offset, Span<byte> buffer)
    {
        if (_fork is null || offset > _fork.Length - buffer.Length)
            throw Damaged("a compressed file's chunk is out of bounds");
        _fork.Position = offset;
        _fork.ReadExactly(buffer);
    }

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => _length;

    public override long Position
    {
        get => _position;
        set => throw new NotSupportedException();
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        if (buffer.Length == 0 || _position >= _length)
            return 0;
        var number = InFork ? _position / ChunkSize : 0;
        if (number != _chunkNumber)
            Load(number);
        var within = (int)(_position - number * ChunkSize);
        var take = Math.Min(buffer.Length, _chunk.Length - within);
        _chunk.AsSpan(within, take).CopyTo(buffer);
        _position += take;
        return take;
    }

    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _fork?.Dispose();
        base.Dispose(disposing);
    }
}
