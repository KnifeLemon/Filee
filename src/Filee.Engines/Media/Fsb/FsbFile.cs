// Reads an FMOD sound bank's tables and hands out bounded readers over each subsound's bytes.

using System.Buffers.Binary;
using Microsoft.Win32.SafeHandles;

namespace Filee.Engines.Media.Fsb;

/// <summary>An opened and validated FMOD sound bank (FSB1 to FSB5).</summary>
internal sealed class FsbFile : IDisposable
{
    /// <summary>Banks larger than this in any count are refused before their tables are read.</summary>
    internal const int MaxSamples = 65536;

    /// <summary>Header, sample-header and name tables over this many bytes are refused.</summary>
    internal const int MaxTableBytes = 64 * 1024 * 1024;

    /// <summary>Decoded PCM of one bank may not pass this many bytes (16-bit WAV, all subsounds).</summary>
    internal const long MaxPcmBytes = 1024L * 1024 * 1024;

    private readonly FileStream _stream;
    private readonly SafeFileHandle _handle;

    private FsbFile(FileStream stream)
    {
        _stream = stream;
        _handle = stream.SafeFileHandle;
    }

    public long Length => _stream.Length;
    public string Magic { get; internal set; } = "";
    public uint Version { get; internal set; }
    public uint GlobalFlags { get; internal set; }
    public List<FsbSample> Samples { get; } = [];

    /// <summary>Opens a bank, validates its tables and checks its decoded size fits Filee's limits.</summary>
    public static FsbFile Open(string path)
    {
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
        var file = new FsbFile(stream);
        try
        {
            file.Parse();
            file.Validate();
            return file;
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    /// <summary>Reads exactly <paramref name="buffer"/>.Length bytes at <paramref name="offset"/>, or throws.</summary>
    public void ReadAt(long offset, Span<byte> buffer)
    {
        if (offset < 0 || buffer.Length > Length - offset)
            throw FsbErrors.Invalid();
        while (!buffer.IsEmpty)
        {
            var read = RandomAccess.Read(_handle, buffer, offset);
            if (read <= 0)
                throw FsbErrors.Invalid();
            buffer = buffer[read..];
            offset += read;
        }
    }

    public FsbRangeReader OpenRange(long offset, long length)
    {
        if (offset < 0 || length < 0 || length > Length - offset)
            throw FsbErrors.Invalid();
        return new FsbRangeReader(_handle, offset, length);
    }

    /// <summary>A sequential reader over the sample's bytes.</summary>
    public FsbRangeReader OpenSample(FsbSample sample) => OpenRange(sample.DataOffset, sample.DataLength);

    private void Parse()
    {
        if (Length < 16)
            throw FsbErrors.Invalid();
        Span<byte> head = stackalloc byte[16];
        ReadAt(0, head);
        Magic = System.Text.Encoding.ASCII.GetString(head[..4]);
        if (Magic is "FSB5")
            Fsb5Parser.Parse(this);
        else if (Magic[..3] == "FSB" && Magic[3] is >= '1' and <= '4')
            FsbLegacyParser.Parse(this, Magic[3] - '0');
        else
            throw FsbErrors.Invalid();
    }

    private void Validate()
    {
        if (Samples.Count == 0)
            throw FsbErrors.NoSounds();
        long pcm = 0;
        foreach (var sample in Samples)
        {
            if (sample.SampleCount <= 0 || sample.Channels is < 1 or > 32 || sample.Rate is < 1 or > 768000)
                throw FsbErrors.Invalid();
            if (sample.DataOffset < 0 || sample.DataLength <= 0 || sample.DataOffset > Length - sample.DataLength)
                throw FsbErrors.Invalid();
            if (sample.Codec == FsbCodec.GcAdpcm
                && (sample.Coefs is not { } coefs || coefs.Length < (sample.Channels - 1) * sample.CoefStride + 32))
                throw FsbErrors.Invalid();
            pcm += (long)sample.SampleCount * sample.Channels * 2;
            if (pcm > MaxPcmBytes)
                throw FsbErrors.TooLarge();
        }
    }

    internal static uint U32(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]);
    internal static int I32(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadInt32LittleEndian(data[offset..]);
    internal static ushort U16(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt16LittleEndian(data[offset..]);
    internal static ulong U64(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt64LittleEndian(data[offset..]);

    internal static string Utf8Name(ReadOnlySpan<byte> raw)
    {
        var end = raw.IndexOf((byte)0);
        if (end >= 0)
            raw = raw[..end];
        if (raw.Length > 512)
            raw = raw[..512];
        return System.Text.Encoding.UTF8.GetString(raw).Trim();
    }

    public void Dispose() => _stream.Dispose();
}

/// <summary>Reads a bounded byte range sequentially, buffered, and supports random reads inside it.</summary>
internal sealed class FsbRangeReader : IDisposable
{
    private const int BlockBytes = 1 << 16;

    private readonly SafeFileHandle _handle;
    private readonly long _start;
    private readonly long _length;
    private readonly byte[] _buffer = new byte[BlockBytes];
    private long _bufferStart = -1;
    private int _bufferCount;
    private long _position;

    internal FsbRangeReader(SafeFileHandle handle, long start, long length)
    {
        _handle = handle;
        _start = start;
        _length = length;
    }

    public long Position => _position;
    public long Length => _length;
    public long Remaining => _length - _position;

    private void Fill()
    {
        if (_position >= _length)
        {
            _bufferCount = 0;
            return;
        }
        _bufferStart = _position;
        var want = (int)Math.Min(_buffer.Length, _length - _position);
        _bufferCount = ReadAtAbsolute(_start + _position, _buffer.AsSpan(0, want));
    }

    private int ReadAtAbsolute(long offset, Span<byte> target)
    {
        var total = 0;
        while (total < target.Length)
        {
            var n = RandomAccess.Read(_handle, target[total..], offset + total);
            if (n <= 0)
                break;
            total += n;
        }
        return total;
    }

    public int Read(Span<byte> destination)
    {
        var total = 0;
        while (total < destination.Length && _position < _length)
        {
            if (_bufferCount == 0 || _position < _bufferStart || _position >= _bufferStart + _bufferCount)
                Fill();
            if (_bufferCount == 0)
                break;
            var inBuffer = (int)(_position - _bufferStart);
            var take = Math.Min(Math.Min(_bufferCount - inBuffer, destination.Length - total), (int)Math.Min(int.MaxValue, Remaining));
            _buffer.AsSpan(inBuffer, take).CopyTo(destination.Slice(total, take));
            _position += take;
            total += take;
        }
        return total;
    }

    public void ReadExactly(Span<byte> destination)
    {
        if (Read(destination) != destination.Length)
            throw FsbErrors.Invalid();
    }

    public byte ReadByte()
    {
        Span<byte> one = stackalloc byte[1];
        ReadExactly(one);
        return one[0];
    }

    public ushort ReadUInt16Little()
    {
        Span<byte> two = stackalloc byte[2];
        ReadExactly(two);
        return BinaryPrimitives.ReadUInt16LittleEndian(two);
    }

    public void Skip(long count)
    {
        if (count < 0 || count > Remaining)
            throw FsbErrors.Invalid();
        _position += count;
    }

    /// <summary>Reads exactly at a relative offset without moving the sequential position.</summary>
    public void ReadAt(long relativeOffset, Span<byte> destination)
    {
        if (relativeOffset < 0 || destination.Length > _length - relativeOffset)
            throw FsbErrors.Invalid();
        if (ReadAtAbsolute(_start + relativeOffset, destination) != destination.Length)
            throw FsbErrors.Invalid();
    }

    public void Dispose()
    {
    }
}
