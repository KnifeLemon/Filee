// Test-only SILK v3 bitstream builder: range-encodes one silent unvoiced 20 ms frame with zero pulses at any
// internal sampling rate, plus the container headers Filee accepts. No committed sample files are needed.

using Filee.Engines.Media.Silk;

namespace Filee.Engines.Tests;

internal static class SilkTestEncoder
{
    public const int Rate8K = 0;
    public const int Rate12K = 1;
    public const int Rate16K = 2;
    public const int Rate24K = 3;

    public static byte[] Frame(int rateIndex = Rate24K)
    {
        var encoder = new RangeEncoder();
        encoder.Encode(rateIndex, SilkTables.SamplingRatesCdf, 0);
        encoder.Encode(2, SilkTables.TypeOffsetCdf, 0);
        encoder.Encode(32, SilkTables.GainCdf, 65);
        for (var i = 0; i < 3; i++)
            encoder.Encode(5, SilkTables.DeltaGainCdf, 0);
        var codebook = rateIndex == Rate8K ? SilkNlsf10Cb1.Codebook : SilkNlsf16Cb1.Codebook;
        for (var stage = 0; stage < codebook.CdfOffsets.Length; stage++)
            encoder.Encode(0, codebook.Cdf, codebook.CdfOffsets[stage]);
        encoder.Encode(4, SilkTables.NlsfInterpolationCdf, 0);
        encoder.Encode(2, SilkTables.SeedCdf, 0);
        encoder.Encode(0, SilkTables.RateLevelsCdf, 10);
        var frameLength = SilkTables.SamplingRates[rateIndex] * 20;
        for (var block = 0; block < frameLength / 16; block++)
            encoder.Encode(0, SilkTables.PulsesPerBlockCdf, 0);
        encoder.Encode(0, SilkTables.VadFlagCdf, 0);
        encoder.Encode(0, SilkTables.FrameTerminationCdf, 0);
        return encoder.Finish();
    }

    public static byte[] File(int rateIndex = Rate24K, string header = "wechat", bool endMarker = false)
    {
        var packet = Frame(rateIndex);
        using var stream = new MemoryStream();
        if (header == "amr")
            stream.Write("#!AMR\n"u8);
        if (header is "wechat" or "amr")
            stream.WriteByte(0x02);
        stream.Write("#!SILK_V3"u8);
        stream.WriteByte((byte)packet.Length);
        stream.WriteByte((byte)(packet.Length >> 8));
        stream.Write(packet);
        if (endMarker)
        {
            stream.WriteByte(0xFF);
            stream.WriteByte(0xFF);
        }
        return stream.ToArray();
    }

    private sealed class RangeEncoder
    {
        private readonly byte[] _buffer = new byte[1024];
        private int _bufferIx;
        private uint _baseQ32;
        private uint _rangeQ16 = 0xFFFF;

        public void Encode(int symbol, int[] cdf, int start)
        {
            var low = (uint)cdf[start + symbol];
            var high = (uint)cdf[start + symbol + 1];
            var baseTmp = _baseQ32;
            _baseQ32 += _rangeQ16 * low;
            var rangeQ32 = _rangeQ16 * (high - low);
            if (_baseQ32 < baseTmp)
                PropagateCarry(_bufferIx);
            if ((rangeQ32 & 0xFF000000) != 0)
            {
                _rangeQ16 = rangeQ32 >> 16;
            }
            else
            {
                if ((rangeQ32 & 0xFFFF0000) != 0)
                {
                    _rangeQ16 = rangeQ32 >> 8;
                }
                else
                {
                    _rangeQ16 = rangeQ32;
                    _buffer[_bufferIx++] = (byte)(_baseQ32 >> 24);
                    _baseQ32 <<= 8;
                }
                _buffer[_bufferIx++] = (byte)(_baseQ32 >> 24);
                _baseQ32 <<= 8;
            }
        }

        public byte[] Finish()
        {
            var baseQ24 = _baseQ32 >> 8;
            var bitsInStream = BitLength();
            var bitsToStore = bitsInStream - (_bufferIx << 3);
            baseQ24 += 0x00800000u >> (bitsToStore - 1);
            baseQ24 &= 0xFFFFFFFFu << (24 - bitsToStore);
            if ((baseQ24 & 0x01000000) != 0)
                PropagateCarry(_bufferIx);
            var nBytes = (bitsInStream + 7) >> 3;
            if (_bufferIx < _buffer.Length)
            {
                _buffer[_bufferIx++] = (byte)(baseQ24 >> 16);
                if (bitsToStore > 8 && _bufferIx < _buffer.Length)
                    _buffer[_bufferIx++] = (byte)(baseQ24 >> 8);
            }
            if ((bitsInStream & 7) != 0)
                _buffer[nBytes - 1] |= (byte)(0xFF >> (bitsInStream & 7));
            return _buffer.AsSpan(0, _bufferIx).ToArray();
        }

        private void PropagateCarry(int index)
        {
            var at = index;
            while (at > 0)
            {
                at--;
                _buffer[at]++;
                if (_buffer[at] != 0)
                    break;
            }
        }

        private int BitLength() => (_bufferIx << 3) + BitOperationsLeadingZeros((int)(_rangeQ16 - 1)) - 14;

        private static int BitOperationsLeadingZeros(int value) => System.Numerics.BitOperations.LeadingZeroCount((uint)value);
    }
}
