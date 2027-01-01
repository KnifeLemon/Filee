// Decoders for the ADPCM codecs found in FMOD banks: IMA (Xbox and multichannel layouts), GameCube DSP, PSX VAG and FADPCM.

using System.Buffers.Binary;

namespace Filee.Engines.Media.Fsb;

internal static class FsbAdpcm
{
    private static readonly int[] ImaStep =
    [
        7, 8, 9, 10, 11, 12, 13, 14, 16, 17, 19, 21, 23, 25, 28, 31,
        34, 37, 41, 45, 50, 55, 60, 66, 73, 80, 88, 97, 107, 118, 130, 143,
        157, 173, 190, 209, 230, 253, 279, 307, 337, 371, 408, 449, 494, 544, 598, 658,
        724, 796, 876, 963, 1060, 1166, 1282, 1411, 1552, 1707, 1878, 2066, 2272, 2499, 2749, 3024,
        3327, 3660, 4026, 4428, 4871, 5358, 5894, 6484, 7132, 7845, 8630, 9493, 10442, 11487, 12635, 13899,
        15289, 16818, 18500, 20350, 22385, 24623, 27086, 29794, 32767,
    ];

    private static readonly sbyte[] ImaIndexDelta = [-1, -1, -1, -1, 2, 4, 6, 8, -1, -1, -1, -1, 2, 4, 6, 8];

    // PSX ADPCM coefficients, fixed point with 64 as 1.0.
    private static readonly int[][] PsxCoefs = [[0, 0], [60, 0], [115, -52], [98, -55], [122, -60]];

    // FMOD's FADPCM reuses the PSX filter shapes with its own coefficient order and header.
    private static readonly int[][] FadCoefs = [[0, 0], [60, 0], [122, 60], [115, 52], [98, 55], [0, 0], [0, 0]];

    public static void DecodeIma(FsbFile file, FsbSample sample, FsbPcmSink sink, CancellationToken cancellationToken)
    {
        if (sample.FsbIma)
            DecodeFsbIma(file, sample, sink, cancellationToken);
        else if (sample.Channels == 1)
            DecodeXboxImaMono(file, sample, sink, cancellationToken);
        else if (sample.Channels == 2)
            DecodeXboxImaStereo(file, sample, sink, cancellationToken);
        else
            throw FsbErrors.Unsupported(sample.Codec);
    }

    private static void ImaNibble(ref int history, ref int index, int nibble)
    {
        var step = ImaStep[index];
        var delta = step >> 3;
        if ((nibble & 1) != 0)
            delta += step >> 2;
        if ((nibble & 2) != 0)
            delta += step >> 1;
        if ((nibble & 4) != 0)
            delta += step;
        if ((nibble & 8) != 0)
            delta = -delta;
        history = Math.Clamp(history + delta, -32768, 32767);
        index = Math.Clamp(index + ImaIndexDelta[nibble], 0, 88);
    }

    private static int StepIndex(byte value) => Math.Clamp((int)(sbyte)value, 0, 88);

    private static void DecodeXboxImaMono(FsbFile file, FsbSample sample, FsbPcmSink sink, CancellationToken cancellationToken)
    {
        const int BlockSize = 36;
        const int SamplesPerBlock = 64;
        var blocks = (sample.SampleCount + SamplesPerBlock - 1) / SamplesPerBlock;
        if (sample.DataLength < (long)blocks * BlockSize)
            throw FsbErrors.Invalid();
        using var reader = file.OpenSample(sample);
        var block = new byte[BlockSize];
        var decoded = new short[SamplesPerBlock];
        var left = sample.SampleCount;
        for (var b = 0; b < blocks; b++)
        {
            if ((b & 255) == 0)
                cancellationToken.ThrowIfCancellationRequested();
            reader.ReadExactly(block);
            var history = (int)BinaryPrimitives.ReadInt16LittleEndian(block.AsSpan(0));
            var index = StepIndex(block[2]);
            decoded[0] = (short)history;
            for (var i = 1; i < SamplesPerBlock; i++)
            {
                var value = block[4 + (i - 1) / 2];
                var nibble = ((i - 1) & 1) == 0 ? value & 0x0f : value >> 4;
                ImaNibble(ref history, ref index, nibble);
                decoded[i] = (short)history;
            }
            var count = Math.Min(left, SamplesPerBlock);
            sink.WriteFrames(decoded.AsSpan(0, count));
            left -= count;
        }
    }

    private static void DecodeXboxImaStereo(FsbFile file, FsbSample sample, FsbPcmSink sink, CancellationToken cancellationToken)
    {
        const int BlockSize = 72;
        const int SamplesPerBlock = 64;
        var blocks = (sample.SampleCount + SamplesPerBlock - 1) / SamplesPerBlock;
        if (sample.DataLength < (long)blocks * BlockSize)
            throw FsbErrors.Invalid();
        using var reader = file.OpenSample(sample);
        var block = new byte[BlockSize];
        var leftChannel = new short[SamplesPerBlock];
        var rightChannel = new short[SamplesPerBlock];
        var frames = new short[SamplesPerBlock * 2];
        var left = sample.SampleCount;
        for (var b = 0; b < blocks; b++)
        {
            if ((b & 255) == 0)
                cancellationToken.ThrowIfCancellationRequested();
            reader.ReadExactly(block);
            var history = new int[2];
            var index = new int[2];
            for (var ch = 0; ch < 2; ch++)
            {
                history[ch] = BinaryPrimitives.ReadInt16LittleEndian(block.AsSpan(4 * ch));
                index[ch] = StepIndex(block[4 * ch + 2]);
            }
            leftChannel[0] = (short)history[0];
            rightChannel[0] = (short)history[1];
            for (var i = 1; i < SamplesPerBlock; i++)
            {
                var byteOffset = 8 + 8 * ((i - 1) / 8) + (((i - 1) % 8) >> 1);
                var shift = ((i - 1) & 1) == 0 ? 0 : 4;
                var low = block[byteOffset] >> shift & 0x0f;
                var high = block[byteOffset + 4] >> shift & 0x0f;
                ImaNibble(ref history[0], ref index[0], low);
                ImaNibble(ref history[1], ref index[1], high);
                leftChannel[i] = (short)history[0];
                rightChannel[i] = (short)history[1];
            }
            var count = Math.Min(left, SamplesPerBlock);
            for (var i = 0; i < count; i++)
            {
                frames[2 * i] = leftChannel[i];
                frames[2 * i + 1] = rightChannel[i];
            }
            sink.WriteFrames(frames.AsSpan(0, count * 2));
            left -= count;
        }
    }

    private static void DecodeFsbIma(FsbFile file, FsbSample sample, FsbPcmSink sink, CancellationToken cancellationToken)
    {
        const int SamplesPerBlock = 64;
        var channels = sample.Channels;
        var blockSize = 36 * channels;
        var blocks = (sample.SampleCount + SamplesPerBlock - 1) / SamplesPerBlock;
        if (sample.DataLength < (long)blocks * blockSize)
            throw FsbErrors.Invalid();
        using var reader = file.OpenSample(sample);
        var block = new byte[blockSize];
        var history = new int[channels];
        var index = new int[channels];
        var perChannel = new short[channels][];
        for (var ch = 0; ch < channels; ch++)
            perChannel[ch] = new short[SamplesPerBlock];
        var frames = new short[SamplesPerBlock * channels];
        var left = sample.SampleCount;
        for (var b = 0; b < blocks; b++)
        {
            if ((b & 255) == 0)
                cancellationToken.ThrowIfCancellationRequested();
            reader.ReadExactly(block);
            for (var ch = 0; ch < channels; ch++)
            {
                history[ch] = BinaryPrimitives.ReadInt16LittleEndian(block.AsSpan(2 * ch));
                index[ch] = StepIndex(block[2 * channels + 2 * ch]);
                perChannel[ch][0] = (short)history[ch];
            }
            for (var i = 1; i < SamplesPerBlock; i++)
            {
                var step = (i - 1) / 4;
                var pair = ((i - 1) % 4) / 2;
                var shift = ((i - 1) & 1) == 0 ? 0 : 4;
                for (var ch = 0; ch < channels; ch++)
                {
                    var value = block[4 * channels + step * 2 * channels + 2 * ch + pair] >> shift & 0x0f;
                    ImaNibble(ref history[ch], ref index[ch], value);
                    perChannel[ch][i] = (short)history[ch];
                }
            }
            var count = Math.Min(left, SamplesPerBlock);
            for (var i = 0; i < count; i++)
                for (var ch = 0; ch < channels; ch++)
                    frames[i * channels + ch] = perChannel[ch][i];
            sink.WriteFrames(frames.AsSpan(0, count * channels));
            left -= count;
        }
    }

    public static void DecodeDsp(FsbFile file, FsbSample sample, FsbPcmSink sink, CancellationToken cancellationToken)
    {
        const int SamplesPerFrame = 14;
        var channels = sample.Channels;
        var coefs = sample.Coefs ?? throw FsbErrors.Invalid();
        var coefficients = new int[channels][];
        for (var ch = 0; ch < channels; ch++)
        {
            var at = ch * sample.CoefStride;
            var values = new int[16];
            for (var i = 0; i < 16; i++)
                values[i] = BinaryPrimitives.ReadInt16BigEndian(coefs.AsSpan(at + i * 2));
            coefficients[ch] = values;
        }

        var framesNeeded = (sample.SampleCount + SamplesPerFrame - 1) / SamplesPerFrame;
        var perChannelBytes = sample.DataLength / channels;
        if (sample.Planar ? perChannelBytes < framesNeeded * 8 : sample.DataLength < framesNeeded * 8L * channels)
            throw FsbErrors.Invalid();

        var readers = new FsbRangeReader[channels];
        FsbRangeReader? shared = null;
        if (sample.Planar)
        {
            for (var ch = 0; ch < channels; ch++)
                readers[ch] = file.OpenRange(sample.DataOffset + ch * perChannelBytes, perChannelBytes);
        }
        else
        {
            shared = file.OpenSample(sample);
        }

        var history1 = new int[channels];
        var history2 = new int[channels];
        var perChannel = new short[channels][];
        for (var ch = 0; ch < channels; ch++)
            perChannel[ch] = new short[SamplesPerFrame];
        var frame8 = new byte[channels * 8];
        var framed = new byte[8];
        var decoded = new short[SamplesPerFrame * channels];
        var left = sample.SampleCount;
        for (var f = 0; f < framesNeeded; f++)
        {
            if ((f & 1023) == 0)
                cancellationToken.ThrowIfCancellationRequested();
            if (sample.Planar)
            {
                for (var ch = 0; ch < channels; ch++)
                    readers[ch].ReadExactly(framed);
            }
            else
            {
                shared!.ReadExactly(frame8);
            }
            for (var ch = 0; ch < channels; ch++)
            {
                ReadOnlySpan<byte> source;
                if (sample.Planar)
                {
                    source = framed;
                }
                else
                {
                    // Flatten the 2-byte chunks this channel owns from the shared frame.
                    for (var i = 0; i < 8; i++)
                        framed[i] = frame8[(i / 2) * 2 * channels + 2 * ch + i % 2];
                    source = framed;
                }
                var header = source[0];
                var scale = 1 << (header & 0x0f);
                var coefIndex = (header >> 4) & 0x0f;
                if (coefIndex > 7)
                    coefIndex = 7;
                var c1 = coefficients[ch][coefIndex * 2];
                var c2 = coefficients[ch][coefIndex * 2 + 1];
                for (var i = 0; i < SamplesPerFrame; i++)
                {
                    var nibble = (i & 1) == 0 ? source[1 + i / 2] >> 4 : source[1 + i / 2] & 0x0f;
                    var signed = nibble >= 8 ? nibble - 16 : nibble;
                    var value = ((long)signed * scale << 11) + 1024 + (long)c1 * history1[ch] + (long)c2 * history2[ch];
                    value >>= 11;
                    var sampleValue = (short)Math.Clamp(value, -32768, 32767);
                    history2[ch] = history1[ch];
                    history1[ch] = sampleValue;
                    perChannel[ch][i] = sampleValue;
                }
            }
            var count = Math.Min(left, SamplesPerFrame);
            for (var i = 0; i < count; i++)
                for (var ch = 0; ch < channels; ch++)
                    decoded[i * channels + ch] = perChannel[ch][i];
            sink.WriteFrames(decoded.AsSpan(0, count * channels));
            left -= count;
        }
    }

    public static void DecodeVag(FsbFile file, FsbSample sample, FsbPcmSink sink, CancellationToken cancellationToken)
    {
        const int SamplesPerFrame = 28;
        var channels = sample.Channels;
        var framesNeeded = (sample.SampleCount + SamplesPerFrame - 1) / SamplesPerFrame;
        var perChannelBytes = sample.DataLength / channels;
        if (sample.Planar ? perChannelBytes < framesNeeded * 16 : sample.DataLength < framesNeeded * 16L * channels)
            throw FsbErrors.Invalid();
        var readers = new FsbRangeReader[channels];
        FsbRangeReader? shared = null;
        if (sample.Planar)
        {
            for (var ch = 0; ch < channels; ch++)
                readers[ch] = file.OpenRange(sample.DataOffset + ch * perChannelBytes, perChannelBytes);
        }
        else
        {
            shared = file.OpenSample(sample);
        }
        var history1 = new int[channels];
        var history2 = new int[channels];
        var perChannel = new short[channels][];
        for (var ch = 0; ch < channels; ch++)
            perChannel[ch] = new short[SamplesPerFrame];
        var frame16 = new byte[channels * 16];
        var framed = new byte[16];
        var decoded = new short[SamplesPerFrame * channels];
        var left = sample.SampleCount;
        for (var f = 0; f < framesNeeded; f++)
        {
            if ((f & 1023) == 0)
                cancellationToken.ThrowIfCancellationRequested();
            if (sample.Planar)
            {
                for (var ch = 0; ch < channels; ch++)
                    readers[ch].ReadExactly(framed);
            }
            else
            {
                shared!.ReadExactly(frame16);
            }
            for (var ch = 0; ch < channels; ch++)
            {
                var source = sample.Planar ? framed : frame16.AsSpan(ch * 16, 16);
                var header = source[0];
                var coefIndex = header >> 4;
                if (coefIndex >= PsxCoefs.Length)
                    coefIndex = 0;
                var shift = header & 0x0f;
                if (shift > 12)
                    shift = 9;
                var c1 = PsxCoefs[coefIndex][0];
                var c2 = PsxCoefs[coefIndex][1];
                var silent = (source[1] & 0x0f) >= 7;
                for (var i = 0; i < SamplesPerFrame; i++)
                {
                    var value = source[2 + i / 2];
                    var nibble = (i & 1) == 0 ? value & 0x0f : value >> 4;
                    int decodedSample = 0;
                    if (!silent)
                    {
                        var signed = nibble >= 8 ? nibble - 16 : nibble;
                        var scaled = ((long)signed << 12) >> shift;
                        var prediction = ((long)c1 * history1[ch] + (long)c2 * history2[ch]) >> 6;
                        decodedSample = (short)Math.Clamp(scaled + prediction, -32768, 32767);
                    }
                    history2[ch] = history1[ch];
                    history1[ch] = decodedSample;
                    perChannel[ch][i] = (short)decodedSample;
                }
            }
            var count = Math.Min(left, SamplesPerFrame);
            for (var i = 0; i < count; i++)
                for (var ch = 0; ch < channels; ch++)
                    decoded[i * channels + ch] = perChannel[ch][i];
            sink.WriteFrames(decoded.AsSpan(0, count * channels));
            left -= count;
        }
    }

    public static void DecodeFadPcm(FsbFile file, FsbSample sample, FsbPcmSink sink, CancellationToken cancellationToken)
    {
        const int BytesPerChannelFrame = 0x8c;
        const int SamplesPerFrame = 256;
        var channels = sample.Channels;
        var framesNeeded = (sample.SampleCount + SamplesPerFrame - 1) / SamplesPerFrame;
        if (sample.DataLength < (long)framesNeeded * BytesPerChannelFrame * channels)
            throw FsbErrors.Invalid();
        using var reader = file.OpenSample(sample);
        var raw = new byte[BytesPerChannelFrame * channels];
        var perChannel = new short[channels][];
        for (var ch = 0; ch < channels; ch++)
            perChannel[ch] = new short[SamplesPerFrame];
        var decoded = new short[SamplesPerFrame * channels];
        var left = sample.SampleCount;
        for (var f = 0; f < framesNeeded; f++)
        {
            if ((f & 63) == 0)
                cancellationToken.ThrowIfCancellationRequested();
            reader.ReadExactly(raw);
            for (var ch = 0; ch < channels; ch++)
            {
                var frame = raw.AsSpan(ch * BytesPerChannelFrame, BytesPerChannelFrame);
                var coefs = BinaryPrimitives.ReadUInt32LittleEndian(frame);
                var shifts = BinaryPrimitives.ReadUInt32LittleEndian(frame[4..]);
                var history1 = BinaryPrimitives.ReadInt16LittleEndian(frame[8..]);
                var history2 = BinaryPrimitives.ReadInt16LittleEndian(frame[10..]);
                var output = perChannel[ch];
                var at = 0;
                for (var set = 0; set < 8; set++)
                {
                    var index = (int)((coefs >> (set * 4)) & 0x0f) % 7;
                    var shift = (int)((shifts >> (set * 4)) & 0x0f);
                    var c1 = FadCoefs[index][0];
                    var c2 = FadCoefs[index][1];
                    for (var word = 0; word < 4; word++)
                    {
                        var nibbles = BinaryPrimitives.ReadUInt32LittleEndian(frame[(0x0c + 0x10 * set + 0x04 * word)..]);
                        for (var k = 0; k < 8; k++)
                        {
                            var nibble = (int)((nibbles >> (k * 4)) & 0x0f);
                            var signed = nibble >= 8 ? nibble - 16 : nibble;
                            var value = ((long)signed << (6 + shift)) + (long)history1 * c1 - (long)history2 * c2;
                            value >>= 6;
                            var sampleValue = (short)Math.Clamp(value, -32768, 32767);
                            history2 = history1;
                            history1 = sampleValue;
                            output[at++] = sampleValue;
                        }
                    }
                }
            }
            var count = Math.Min(left, SamplesPerFrame);
            for (var i = 0; i < count; i++)
                for (var ch = 0; ch < channels; ch++)
                    decoded[i * channels + ch] = perChannel[ch][i];
            sink.WriteFrames(decoded.AsSpan(0, count * channels));
            left -= count;
        }
    }
}
