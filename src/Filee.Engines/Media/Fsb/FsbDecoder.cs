// Turns each supported bank subsound into 16-bit PCM frames for FsbWavWriter.

using System.Buffers.Binary;

namespace Filee.Engines.Media.Fsb;

internal static class FsbDecoder
{
    /// <summary>Whether Filee decodes this codec without an external tool.</summary>
    public static bool Supports(FsbCodec codec) => codec is FsbCodec.Pcm8 or FsbCodec.Pcm16 or FsbCodec.Pcm24 or FsbCodec.Pcm32
        or FsbCodec.PcmFloat or FsbCodec.GcAdpcm or FsbCodec.ImaAdpcm or FsbCodec.Vag or FsbCodec.Mpeg or FsbCodec.FadPcm;

    public static void Decode(FsbFile file, FsbSample sample, FsbWavWriter writer, CancellationToken cancellationToken)
    {
        var sink = new FsbPcmSink(writer, sample.Channels);
        switch (sample.Codec)
        {
            case FsbCodec.Pcm8:
            case FsbCodec.Pcm16:
            case FsbCodec.Pcm24:
            case FsbCodec.Pcm32:
            case FsbCodec.PcmFloat:
                DecodePcm(file, sample, sink, cancellationToken);
                break;
            case FsbCodec.GcAdpcm:
                FsbAdpcm.DecodeDsp(file, sample, sink, cancellationToken);
                break;
            case FsbCodec.ImaAdpcm:
                FsbAdpcm.DecodeIma(file, sample, sink, cancellationToken);
                break;
            case FsbCodec.Vag:
                FsbAdpcm.DecodeVag(file, sample, sink, cancellationToken);
                break;
            case FsbCodec.FadPcm:
                FsbAdpcm.DecodeFadPcm(file, sample, sink, cancellationToken);
                break;
            default:
                throw FsbErrors.Unsupported(sample.Codec);
        }
        sink.Flush();
    }

    private static void DecodePcm(FsbFile file, FsbSample sample, FsbPcmSink sink, CancellationToken cancellationToken)
    {
        var channels = sample.Channels;
        var bytesPerSample = sample.Codec switch
        {
            FsbCodec.Pcm8 => 1,
            FsbCodec.Pcm16 => 2,
            FsbCodec.Pcm24 => 3,
            _ => 4,
        };
        var needed = (long)sample.SampleCount * channels * bytesPerSample;
        if (sample.DataLength < needed)
            throw FsbErrors.Invalid();

        const int ChunkFrames = 2048;
        var chunk = new byte[ChunkFrames * channels * bytesPerSample];
        var frames = new short[ChunkFrames * channels];
        using var reader = file.OpenSample(sample);
        var left = sample.SampleCount;
        while (left > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var count = Math.Min(left, ChunkFrames);
            var samples = count * channels;
            reader.ReadExactly(chunk.AsSpan(0, samples * bytesPerSample));
            switch (sample.Codec)
            {
                case FsbCodec.Pcm8:
                    for (var i = 0; i < samples; i++)
                    {
                        var b = sample.Pcm8Unsigned ? chunk[i] - 128 : (sbyte)chunk[i];
                        frames[i] = (short)(b << 8);
                    }
                    break;
                case FsbCodec.Pcm16:
                    for (var i = 0; i < samples; i++)
                    {
                        var span = chunk.AsSpan(i * 2, 2);
                        frames[i] = sample.BigEndian ? BinaryPrimitives.ReadInt16BigEndian(span) : BinaryPrimitives.ReadInt16LittleEndian(span);
                    }
                    break;
                case FsbCodec.Pcm24:
                    for (var i = 0; i < samples; i++)
                    {
                        var at = i * 3;
                        var value = chunk[at] | chunk[at + 1] << 8 | (sbyte)chunk[at + 2] << 16;
                        frames[i] = (short)(value >> 8);
                    }
                    break;
                case FsbCodec.Pcm32:
                    for (var i = 0; i < samples; i++)
                        frames[i] = (short)(BinaryPrimitives.ReadInt32LittleEndian(chunk.AsSpan(i * 4)) >> 16);
                    break;
                default:
                    for (var i = 0; i < samples; i++)
                    {
                        var value = BinaryPrimitives.ReadInt32LittleEndian(chunk.AsSpan(i * 4));
                        var f = BitConverter.Int32BitsToSingle(value);
                        frames[i] = float.IsNaN(f) ? (short)0 : (short)Math.Clamp(Math.Round(f * 32768.0), -32768, 32767);
                    }
                    break;
            }
            sink.WriteFrames(frames.AsSpan(0, samples));
            left -= count;
        }
    }
}

/// <summary>Buffers decoded interleaved frames before handing them to the WAV writer.</summary>
internal sealed class FsbPcmSink(FsbWavWriter writer, int channels)
{
    private const int BufferFrames = 4096;
    private readonly short[] _buffer = new short[BufferFrames * channels];
    private int _length;

    public void WriteFrames(ReadOnlySpan<short> interleaved)
    {
        while (!interleaved.IsEmpty)
        {
            var space = _buffer.Length - _length;
            var take = Math.Min(space, interleaved.Length);
            interleaved[..take].CopyTo(_buffer.AsSpan(_length));
            _length += take;
            interleaved = interleaved[take..];
            if (_length == _buffer.Length)
                Flush();
        }
    }

    public void Flush()
    {
        if (_length == 0)
            return;
        writer.WriteFrames(_buffer.AsSpan(0, _length));
        _length = 0;
    }
}
