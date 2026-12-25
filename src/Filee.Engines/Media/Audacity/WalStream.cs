// A database file as SQLite would see it with its write-ahead log applied, read from the public format description
// (https://www.sqlite.org/fileformat2.html#walformat). Only frames whose salts and checksums hold, up to the last
// commit, count; nothing is written.

using System.Buffers.Binary;

namespace Filee.Engines.Media.Audacity;

/// <summary>A read-only view of a database file with the committed pages of its <c>-wal</c> file laid over it.</summary>
internal sealed class WalStream : Stream
{
    private const int HeaderSize = 32;
    private const int FrameHeaderSize = 24;

    private readonly Stream _main;
    private readonly Stream _wal;
    private readonly Dictionary<uint, long> _pages;
    private readonly int _pageSize;

    private WalStream(Stream main, Stream wal, Dictionary<uint, long> pages, int pageSize, uint pageCount)
    {
        _main = main;
        _wal = wal;
        _pages = pages;
        _pageSize = pageSize;
        Length = (long)pageCount * pageSize;
    }

    /// <summary>The database at <paramref name="path"/>: the file itself when its log holds nothing committed.</summary>
    public static Stream Open(string path, CancellationToken cancellationToken)
    {
        var main = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
        FileStream? wal = null;
        try
        {
            if (!File.Exists(path + "-wal"))
                return main;
            wal = new FileStream(path + "-wal", FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
            if (Overlay(main, wal, cancellationToken) is { } overlay)
                return overlay;
            wal.Dispose();
            return main;
        }
        catch
        {
            wal?.Dispose();
            main.Dispose();
            throw;
        }
    }

    private static WalStream? Overlay(Stream main, Stream wal, CancellationToken cancellationToken)
    {
        Span<byte> header = stackalloc byte[HeaderSize];
        if (wal.ReadAtLeast(header, HeaderSize, throwOnEndOfStream: false) < HeaderSize)
            return null;
        var magic = BinaryPrimitives.ReadUInt32BigEndian(header);
        var bigEndian = (magic & 1) != 0;
        var pageSize = BinaryPrimitives.ReadUInt32BigEndian(header[8..]);
        (uint S0, uint S1) sum = Checksum(header[..24], default, bigEndian);
        // SQLite ignores a log with a damaged header, so the database file alone is its current state.
        if ((magic & ~1u) != 0x377f0682 || BinaryPrimitives.ReadUInt32BigEndian(header[4..]) != 3007000
            || pageSize is < 512 or > 65536 || (pageSize & (pageSize - 1)) != 0 || !Matches(header[24..], sum))
            return null;

        Span<byte> database = stackalloc byte[18];
        main.Position = 0;
        if (main.ReadAtLeast(database, database.Length, throwOnEndOfStream: false) == database.Length)
        {
            var own = BinaryPrimitives.ReadUInt16BigEndian(database[16..]);
            if ((own == 1 ? 65536u : own) != pageSize)
                throw BinaryXml.Damaged("the write-ahead log has another page size");
        }

        var frame = new byte[FrameHeaderSize + (int)pageSize];
        var committed = new Dictionary<uint, long>();
        var pending = new List<(uint Page, long At)>();
        uint pageCount = 0;
        while (wal.ReadAtLeast(frame, frame.Length, throwOnEndOfStream: false) == frame.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var page = BinaryPrimitives.ReadUInt32BigEndian(frame);
            if (page == 0 || !frame.AsSpan(8, 8).SequenceEqual(header.Slice(16, 8)))
                break;
            sum = Checksum(frame.AsSpan(0, 8), sum, bigEndian);
            sum = Checksum(frame.AsSpan(FrameHeaderSize), sum, bigEndian);
            if (!Matches(frame.AsSpan(16, 8), sum))
                break;
            pending.Add((page, wal.Position - pageSize));
            var commit = BinaryPrimitives.ReadUInt32BigEndian(frame.AsSpan(4));
            if (commit == 0)
                continue;
            foreach (var (number, at) in pending)
                committed[number] = at;
            pending.Clear();
            pageCount = commit;
        }
        return committed.Count == 0 ? null : new WalStream(main, wal, committed, (int)pageSize, pageCount);
    }

    private static (uint, uint) Checksum(ReadOnlySpan<byte> data, (uint S0, uint S1) sum, bool bigEndian)
    {
        var (s0, s1) = sum;
        for (var i = 0; i + 8 <= data.Length; i += 8)
        {
            s0 += Word(data[i..], bigEndian) + s1;
            s1 += Word(data[(i + 4)..], bigEndian) + s0;
        }
        return (s0, s1);

        static uint Word(ReadOnlySpan<byte> at, bool bigEndian) =>
            bigEndian ? BinaryPrimitives.ReadUInt32BigEndian(at) : BinaryPrimitives.ReadUInt32LittleEndian(at);
    }

    private static bool Matches(ReadOnlySpan<byte> stored, (uint S0, uint S1) sum) =>
        BinaryPrimitives.ReadUInt32BigEndian(stored) == sum.S0 && BinaryPrimitives.ReadUInt32BigEndian(stored[4..]) == sum.S1;

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        if (Position >= Length || buffer.IsEmpty)
            return 0;
        var within = (int)(Position % _pageSize);
        var take = (int)Math.Min(Math.Min(buffer.Length, _pageSize - within), Length - Position);
        var page = (uint)(Position / _pageSize) + 1;
        var (source, at) = _pages.TryGetValue(page, out var logged) ? (_wal, logged + within) : (_main, Position);
        source.Position = at;
        var target = buffer[..take];
        var read = source.ReadAtLeast(target, take, throwOnEndOfStream: false);
        target[read..].Clear(); // a page neither file holds: the reader finds it damaged
        Position += take;
        return take;
    }

    public override bool CanRead => true;
    public override bool CanSeek => true;
    public override bool CanWrite => false;
    public override long Length { get; }
    public override long Position { get; set; }

    public override long Seek(long offset, SeekOrigin origin) =>
        Position = offset + origin switch { SeekOrigin.Begin => 0, SeekOrigin.Current => Position, _ => Length };

    public override void Flush()
    {
    }

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _main.Dispose();
            _wal.Dispose();
        }
        base.Dispose(disposing);
    }
}
