// Writes decoded 16-bit PCM as a WAV file, with a smpl chunk for a subsound's loop when it has one.

using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace Filee.Engines.Media.Fsb;

internal sealed class FsbWavWriter : IDisposable
{
    private const int SmplChunkBytes = 8 + 60;
    private readonly FileStream _stream;
    private readonly int _channels;
    private readonly long _expectedFrames;
    private long _frames;

    public FsbWavWriter(string path, int channels, int rate, int frames, long loopStart, long loopEnd, int loopType)
    {
        if (channels is < 1 or > 32 || rate is < 1 or > 768000 || frames <= 0)
            throw FsbErrors.Invalid();
        _channels = channels;
        _expectedFrames = frames;
        var dataBytes = (long)frames * channels * 2;
        var hasLoop = loopStart >= 0 && loopEnd >= loopStart && loopStart < frames;
        if (hasLoop)
        {
            loopEnd = Math.Min(loopEnd, frames - 1);
            hasLoop = loopEnd >= loopStart;
        }
        var totalBytes = 44 + dataBytes + (hasLoop ? SmplChunkBytes : 0);
        if (totalBytes - 8 > uint.MaxValue || dataBytes > uint.MaxValue)
            throw FsbErrors.TooLarge();

        _stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16);
        Span<byte> header = stackalloc byte[44];
        "RIFF"u8.CopyTo(header);
        BinaryPrimitives.WriteUInt32LittleEndian(header[4..], (uint)(totalBytes - 8));
        "WAVE"u8.CopyTo(header[8..]);
        "fmt "u8.CopyTo(header[12..]);
        BinaryPrimitives.WriteUInt32LittleEndian(header[16..], 16);
        BinaryPrimitives.WriteUInt16LittleEndian(header[20..], 1);
        BinaryPrimitives.WriteUInt16LittleEndian(header[22..], (ushort)channels);
        BinaryPrimitives.WriteUInt32LittleEndian(header[24..], (uint)rate);
        BinaryPrimitives.WriteUInt32LittleEndian(header[28..], (uint)(rate * channels * 2));
        BinaryPrimitives.WriteUInt16LittleEndian(header[32..], (ushort)(channels * 2));
        BinaryPrimitives.WriteUInt16LittleEndian(header[34..], 16);
        "data"u8.CopyTo(header[36..]);
        BinaryPrimitives.WriteUInt32LittleEndian(header[40..], (uint)dataBytes);
        _stream.Write(header);
        _loop = hasLoop ? (loopStart, loopEnd, loopType) : null;
        _samplePeriod = (uint)Math.Round(1_000_000_000.0 / rate);
    }

    private readonly (long Start, long End, int Type)? _loop;
    private readonly uint _samplePeriod;

    public long FramesWritten => _frames;

    public void WriteFrames(ReadOnlySpan<short> interleaved)
    {
        if (interleaved.Length % _channels != 0)
            throw new InvalidOperationException("Interleaved frames must hold whole frames.");
        var count = interleaved.Length / _channels;
        if (count > _expectedFrames - _frames)
            throw FsbErrors.Invalid();
        if (BitConverter.IsLittleEndian)
        {
            _stream.Write(MemoryMarshal.AsBytes(interleaved));
        }
        else
        {
            var bytes = new byte[interleaved.Length * 2];
            for (var i = 0; i < interleaved.Length; i++)
                BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(i * 2), interleaved[i]);
            _stream.Write(bytes);
        }
        _frames += count;
    }

    public void Complete()
    {
        if (_frames != _expectedFrames)
            throw FsbErrors.Invalid();
        if (_loop is { } loop)
        {
            Span<byte> smpl = stackalloc byte[60];
            BinaryPrimitives.WriteUInt32LittleEndian(smpl[0..], 0);
            BinaryPrimitives.WriteUInt32LittleEndian(smpl[4..], 0);
            BinaryPrimitives.WriteUInt32LittleEndian(smpl[8..], _samplePeriod);
            BinaryPrimitives.WriteUInt32LittleEndian(smpl[12..], 60);
            BinaryPrimitives.WriteUInt32LittleEndian(smpl[16..], 0);
            BinaryPrimitives.WriteUInt32LittleEndian(smpl[20..], 0);
            BinaryPrimitives.WriteUInt32LittleEndian(smpl[24..], 0);
            BinaryPrimitives.WriteUInt32LittleEndian(smpl[28..], 1);
            BinaryPrimitives.WriteUInt32LittleEndian(smpl[32..], 0);
            BinaryPrimitives.WriteUInt32LittleEndian(smpl[36..], 0);
            BinaryPrimitives.WriteUInt32LittleEndian(smpl[40..], (uint)(loop.Type == 1 ? 1 : 0));
            BinaryPrimitives.WriteUInt32LittleEndian(smpl[44..], (uint)loop.Start);
            BinaryPrimitives.WriteUInt32LittleEndian(smpl[48..], (uint)loop.End);
            BinaryPrimitives.WriteUInt32LittleEndian(smpl[52..], 0);
            BinaryPrimitives.WriteUInt32LittleEndian(smpl[56..], 0);
            Span<byte> id = stackalloc byte[8];
            "smpl"u8.CopyTo(id);
            BinaryPrimitives.WriteUInt32LittleEndian(id[4..], 60);
            _stream.Write(id);
            _stream.Write(smpl);
        }
        _stream.Flush();
    }

    public void Dispose() => _stream.Dispose();
}
