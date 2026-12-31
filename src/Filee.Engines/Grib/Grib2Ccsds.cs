// CCSDS 121.0-B-3 (AEC / SZIP) adaptive entropy decoder for GRIB2 template 5.42.
// Reads coded data sets (option identifiers, fundamental sequences, split blocks,
// second-extension pairs and zero-block runs) and reverses the preprocessing mapping.

using System.Buffers.Binary;
using System.Numerics;

namespace Filee.Engines.Grib;

internal static class Grib2Ccsds
{
    private const int MaxBlock = 256;
    private const uint Ros = 5;
    private const uint SegmentBlocks = 64;
    private const uint MaxZeroRunFs = 63;

    private const byte FlagSigned = 1;
    private const byte FlagThreeByte = 2;
    private const byte FlagMsb = 4;
    private const byte FlagPreprocess = 8;
    private const byte FlagRestricted = 16;
    private const byte FlagPadRsi = 32;

    public static float[] Decode(ReadOnlySpan<byte> s5, ReadOnlySpan<byte> coded, int count)
    {
        if (s5.Length < 25)
            throw new InvalidDataException("GRIB: truncated CCSDS packing template.");
        var reference = BinaryPrimitives.ReadSingleBigEndian(s5.Slice(11, 4));
        var binary = Grib2Reader.SignMagnitude16(BinaryPrimitives.ReadUInt16BigEndian(s5.Slice(15, 2)));
        var dec = Grib2Reader.SignMagnitude16(BinaryPrimitives.ReadUInt16BigEndian(s5.Slice(17, 2)));
        var bits = s5[19];
        var flags = (byte)(s5[21] & ~FlagPadRsi);
        var blockSize = (int)s5[22];
        var rsi = BinaryPrimitives.ReadUInt16BigEndian(s5.Slice(23, 2));
        if (bits is < 1 or > 32 || blockSize is < 2 or > 256 || blockSize % 2 != 0 ||
            rsi is < 1 or > 4096 || ((flags & FlagRestricted) != 0 && bits is >= 5 and <= 8))
            throw new InvalidDataException("GRIB: invalid CCSDS packing parameters.");
        if (bits == 0)
        {
            var constant = new float[count];
            Array.Fill(constant, reference);
            return constant;
        }
        var (r, step) = Grib2Reader.Scale(reference, binary, dec);
        var samples = new uint[count];
        new Kernel(coded, bits, blockSize, rsi, flags).Run(samples);
        var mask = bits == 32 ? uint.MaxValue : (1u << bits) - 1;
        var values = new float[count];
        for (var i = 0; i < count; i++)
            values[i] = (float)(r + (samples[i] & mask) * step);
        return values;
    }

    private sealed class Kernel
    {
        private readonly BitReader _reader;
        private readonly uint _n;
        private readonly ulong _maxCode;
        private readonly uint _idLen;
        private readonly uint _idUncompressed;
        private readonly int _block;
        private readonly uint _rsi;
        private readonly bool _preprocess;
        private readonly bool _signed;
        private readonly uint _xmax;
        private readonly uint _sign;

        public Kernel(ReadOnlySpan<byte> input, int bits, int blockSize, int rsi, byte flags)
        {
            _reader = new BitReader(input);
            _n = (uint)bits;
            _maxCode = uint.MaxValue >> (32 - bits);
            _idLen = bits switch
            {
                1 or 2 when (flags & FlagRestricted) != 0 => 1,
                3 or 4 when (flags & FlagRestricted) != 0 => 2,
                <= 8 => 3,
                <= 16 => 4,
                _ => 5,
            };
            _idUncompressed = (1u << (int)_idLen) - 1;
            _block = blockSize;
            _rsi = (uint)rsi;
            _preprocess = (flags & FlagPreprocess) != 0;
            _signed = (flags & FlagSigned) != 0;
            _xmax = _signed ? (bits == 32 ? int.MaxValue : (1u << (bits - 1)) - 1) : (uint)_maxCode;
            _sign = bits == 32 ? 0x8000_0000u : 1u << (bits - 1);
        }

        public void Run(uint[] output)
        {
            var produced = 0;
            var blocksInRsi = 0u;
            var last = 0u;
            var buf = new uint[MaxBlock];
            while (produced < output.Length)
            {
                if (blocksInRsi == _rsi)
                    blocksInRsi = 0;
                var hasRef = _preprocess && blocksInRsi == 0;
                var want = Math.Min(_block, output.Length - produced);
                if (want > MaxBlock)
                    throw new InvalidDataException("GRIB: CCSDS block exceeds decoder limit.");
                var id = _reader.Bits((int)_idLen);
                if (id == _idUncompressed)
                {
                    for (var i = 0; i < want; i++)
                        buf[i] = _reader.Bits((int)_n);
                    last = Postprocess(buf, want, hasRef, last);
                    Array.Copy(buf, 0, output, produced, want);
                    produced += want;
                    blocksInRsi++;
                }
                else if (id == 0)
                {
                    var secondExtension = _reader.Bits(1) == 1;
                    if (hasRef)
                        buf[0] = _reader.Bits((int)_n);
                    if (secondExtension)
                    {
                        SecondExtension(buf, hasRef, want);
                        last = Postprocess(buf, want, hasRef, last);
                        Array.Copy(buf, 0, output, produced, want);
                        produced += want;
                        blocksInRsi++;
                    }
                    else
                    {
                        var fs = _reader.FundamentalSequence();
                        var blocks = ZeroRunBlocks(fs, blocksInRsi, _rsi);
                        var run = checked((int)(blocks * (uint)_block));
                        var offset = 0;
                        if (hasRef)
                        {
                            last = _signed ? (buf[0] ^ _sign) - _sign : buf[0];
                            output[produced++] = last;
                            run--;
                            offset = 1;
                        }
                        var value = _preprocess ? last : 0u;
                        var emit = Math.Min(run, output.Length - produced);
                        for (var i = 0; i < emit; i++)
                            output[produced++] = value;
                        blocksInRsi += blocks;
                    }
                }
                else
                {
                    Split(buf, id - 1, hasRef, want);
                    last = Postprocess(buf, want, hasRef, last);
                    Array.Copy(buf, 0, output, produced, want);
                    produced += want;
                    blocksInRsi++;
                }
            }
        }

        private uint Postprocess(uint[] buf, int want, bool hasRef, uint last)
        {
            if (!_preprocess)
                return last;
            var start = 0;
            if (hasRef)
            {
                last = _signed ? (buf[0] ^ _sign) - _sign : buf[0];
                buf[0] = last;
                start = 1;
            }
            for (var i = start; i < want; i++)
            {
                last = _signed ? UnmapSigned(last, buf[i], _xmax) : UnmapUnsigned(last, buf[i], _xmax);
                buf[i] = last;
            }
            return last;
        }

        private void Split(uint[] buf, uint k, bool hasRef, int want)
        {
            var start = hasRef ? 1 : 0;
            if (hasRef)
                buf[0] = _reader.Bits((int)_n);
            var highMax = _maxCode >> (int)k;
            for (var i = start; i < _block; i++)
            {
                var high = _reader.FundamentalSequence();
                if (high > highMax)
                    throw new InvalidDataException("GRIB: CCSDS split value exceeds sample width.");
                buf[i] = (uint)(high << (int)k);
            }
            if (k == 0)
                return;
            for (var i = start; i < want; i++)
                buf[i] |= _reader.Bits((int)k);
            if (k > _n)
                for (var i = start; i < want; i++)
                    if (buf[i] > _maxCode)
                        throw new InvalidDataException("GRIB: CCSDS split value exceeds sample width.");
        }

        private void SecondExtension(uint[] buf, bool hasRef, int want)
        {
            var i = hasRef ? 1 : 0;
            while (i < want)
            {
                var codeword = _reader.FundamentalSequence();
                var (first, second) = SecondExtensionPair(codeword);
                var firstIndex = i;
                if (firstIndex % 2 == 0)
                {
                    buf[i++] = Narrow(first);
                }
                else if (first != 0)
                    throw new InvalidDataException("GRIB: invalid CCSDS second-extension pair by a reference sample.");
                if (i < want)
                    buf[i++] = Narrow(second);
            }
        }

        private uint Narrow(ulong value)
        {
            if (value > _maxCode)
                throw new InvalidDataException("GRIB: CCSDS value exceeds sample width.");
            return (uint)value;
        }

        private static uint ZeroRunBlocks(ulong fs, uint blocksInRsi, uint rsi)
        {
            if (fs > MaxZeroRunFs)
                throw new InvalidDataException("GRIB: CCSDS zero-block run exceeds table.");
            var left = rsi - blocksInRsi;
            var count = fs + 1;
            var blocks = count == Ros
                ? Math.Min(left, SegmentBlocks - blocksInRsi % SegmentBlocks)
                : count < Ros ? (uint)count : (uint)(count - 1);
            if (blocks > left)
                throw new InvalidDataException("GRIB: CCSDS zero-block run exceeds reference sample interval.");
            return blocks;
        }

        private static (ulong First, ulong Second) SecondExtensionPair(ulong codeword)
        {
            var sum = (Isqrt(codeword * 8 + 1) - 1) / 2;
            var beta = codeword - sum * (sum + 1) / 2;
            return (sum - beta, beta);
        }

        private static ulong Isqrt(ulong value)
        {
            var x = (ulong)Math.Sqrt(value);
            while ((x + 1) <= ulong.MaxValue / (x + 1) && (x + 1) * (x + 1) <= value)
                x++;
            while (x * x > value)
                x--;
            return x;
        }

        private static uint UnmapUnsigned(uint last, uint d, uint xmax)
        {
            var half = xmax / 2 + 1;
            var near = (last & half) != 0 ? xmax : 0u;
            if ((d >> 1) + (d & 1) <= (near ^ last))
                return unchecked(last + PredictionError(d));
            return near ^ d;
        }

        private static uint UnmapSigned(uint last, uint d, uint xmax)
        {
            var halfD = (d >> 1) + (d & 1);
            if ((last >> 31) != 0)
            {
                if (halfD <= unchecked(xmax + last + 1))
                    return unchecked(last + PredictionError(d));
                return unchecked(d - xmax - 1);
            }
            if (halfD <= xmax - last)
                return unchecked(last + PredictionError(d));
            return unchecked(xmax - d);
        }

        private static uint PredictionError(uint d) => (d >> 1) ^ ((d & 1) == 0 ? 0u : uint.MaxValue);
    }

    private sealed class BitReader
    {
        private readonly byte[] _input;
        private ulong _acc;
        private int _bits;
        private int _pos;

        public BitReader(ReadOnlySpan<byte> input) => _input = input.ToArray();

        public uint Bits(int n)
        {
            if (_bits < n)
                Refill();
            if (_bits < n)
                throw new InvalidDataException("GRIB: truncated CCSDS stream.");
            var value = (uint)(_acc >> (64 - n));
            _acc <<= n;
            _bits -= n;
            return value;
        }

        public ulong FundamentalSequence()
        {
            ulong zeros = 0;
            while (true)
            {
                var lead = BitOperations.LeadingZeroCount(_acc);
                if (lead < (uint)_bits)
                {
                    _acc <<= (int)lead + 1;
                    _bits -= (int)lead + 1;
                    return zeros + (uint)lead;
                }
                zeros += (uint)_bits;
                _acc = 0;
                _bits = 0;
                Refill();
                if (_bits == 0)
                    throw new InvalidDataException("GRIB: truncated CCSDS fundamental sequence.");
            }
        }

        private void Refill()
        {
            while (_bits <= 56 && _pos < _input.Length)
            {
                _acc |= (ulong)_input[_pos++] << (56 - _bits);
                _bits += 8;
            }
        }
    }
}
