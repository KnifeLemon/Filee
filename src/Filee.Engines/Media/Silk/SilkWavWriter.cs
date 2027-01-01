// Writes the decoded SILK voice as 24 kHz mono 16-bit PCM WAV, patching the RIFF sizes once the stream ends.

using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Filee.Core.Conversion;

namespace Filee.Engines.Media.Silk;

internal sealed class SilkWavWriter : IDisposable
{
    private const int SampleRate = 24000;
    private const int HeaderBytes = 44;
    private const int BytesPerSample = 2;
    private const long MaxSamples = 12L * 3600 * SampleRate;

    private readonly FileStream _stream;
    private long _samples;

    public SilkWavWriter(string path)
    {
        _stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16);
        _stream.Write(new byte[HeaderBytes]);
    }

    public void Write(short[] samples)
    {
        if (samples.Length == 0)
            return;
        if (_samples + samples.Length > MaxSamples)
            throw new ConversionRefusedException("error.silk_too_large", "more than 12 hours");
        _stream.Write(MemoryMarshal.AsBytes(samples.AsSpan()));
        _samples += samples.Length;
    }

    public void Finish()
    {
        var dataBytes = checked((uint)(_samples * BytesPerSample));
        var header = new byte[HeaderBytes];
        "RIFF"u8.CopyTo(header);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(4), checked(dataBytes + HeaderBytes - 8));
        "WAVEfmt "u8.CopyTo(header.AsSpan(8));
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(16), 16);
        BinaryPrimitives.WriteInt16LittleEndian(header.AsSpan(20), 1);
        BinaryPrimitives.WriteInt16LittleEndian(header.AsSpan(22), 1);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(24), SampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(28), SampleRate * BytesPerSample);
        BinaryPrimitives.WriteInt16LittleEndian(header.AsSpan(32), BytesPerSample);
        BinaryPrimitives.WriteInt16LittleEndian(header.AsSpan(34), 16);
        "data"u8.CopyTo(header.AsSpan(36));
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(40), dataBytes);
        _stream.Position = 0;
        _stream.Write(header);
        _stream.Flush();
    }

    public void Dispose() => _stream.Dispose();
}
