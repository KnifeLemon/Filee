using Microsoft.Win32.SafeHandles;

namespace Filee.Engines.Infrastructure;

/// <summary>
/// A file read from the disk in blocks, the last ones kept, so that a library can look through it byte by byte and in
/// any direction without holding all of it in memory. Every read stops once cancelled.
/// </summary>
internal sealed class BlockStream(string path, CancellationToken cancellationToken) : Stream
{
    private const int BlockSize = 64 * 1024;

    private readonly SafeFileHandle _file = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
    private readonly (long Number, byte[]? Bytes, int Length)[] _blocks = new (long, byte[]?, int)[64];
    private long? _length;

    /// <summary>How many blocks were read from the disk.</summary>
    internal int BlocksRead { get; private set; }

    public override bool CanRead => true;
    public override bool CanSeek => true;
    public override bool CanWrite => false;
    public override long Length => _length ??= RandomAccess.GetLength(_file);
    public override long Position { get; set; }

    public override int ReadByte()
    {
        var block = Block();
        if (block.IsEmpty)
            return -1;
        Position++;
        return block[0];
    }

    /// <summary>Fills the buffer unless the file ends: PdfPig takes a shorter read as a damaged file.</summary>
    public override int Read(Span<byte> buffer)
    {
        var total = 0;
        while (total < buffer.Length && Block() is { IsEmpty: false } block)
        {
            var count = Math.Min(block.Length, buffer.Length - total);
            block[..count].CopyTo(buffer[total..]);
            Position += count;
            total += count;
        }
        return total;
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override long Seek(long offset, SeekOrigin origin) => Position = origin switch
    {
        SeekOrigin.Begin => offset,
        SeekOrigin.Current => Position + offset,
        _ => Length + offset,
    };

    /// <summary>What is left of the block at the position; empty at the end of the file.</summary>
    private ReadOnlySpan<byte> Block()
    {
        cancellationToken.ThrowIfCancellationRequested();
        var number = Position / BlockSize;
        ref var block = ref _blocks[number % _blocks.Length];
        if (block.Bytes is null || block.Number != number)
        {
            var bytes = block.Bytes ?? new byte[BlockSize];
            block = default; // not kept half filled when the read fails
            var length = 0;
            for (int read; length < BlockSize && (read = RandomAccess.Read(_file, bytes.AsSpan(length), number * BlockSize + length)) > 0;)
                length += read;
            block = (number, bytes, length);
            BlocksRead++;
        }
        var at = (int)(Position % BlockSize);
        return at < block.Length ? block.Bytes.AsSpan(at, block.Length - at) : [];
    }

    public override void Flush() { }
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _file.Dispose();
        base.Dispose(disposing);
    }
}
