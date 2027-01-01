// Arithmetic range decoder for SILK v3 payloads: decodes symbols from cumulative distributions and reports the stream
// length and normalization errors that the decoder uses to spot damaged frames.

namespace Filee.Engines.Media.Silk;

internal sealed class SilkRangeDecoder
{
    public const int ErrorCdfOutOfRange = -2;
    public const int ErrorNormalizationFailed = -3;
    public const int ErrorZeroIntervalWidth = -4;
    public const int ErrorDecoderCheckFailed = -5;
    public const int ErrorReadBeyondBuffer = -6;
    public const int ErrorIllegalSamplingRate = -7;
    public const int ErrorPayloadTooLong = -8;

    private byte[] _buffer = [];
    private int _bufferLength;
    private int _bufferIx;
    private uint _baseQ32;
    private uint _rangeQ16;

    public int Error { get; private set; }

    /// <summary>Bytes of entropy data after the four bytes buffered in the decoder base.</summary>
    public int BytesRead => _bufferIx;

    public int BufferLength => _bufferLength;

    public void Start(ReadOnlySpan<byte> payload)
    {
        if (payload.Length > 1024)
        {
            Error = ErrorPayloadTooLong;
            return;
        }
        _buffer = new byte[Math.Max(8, payload.Length + 4)];
        payload.CopyTo(_buffer);
        _bufferLength = payload.Length;
        _bufferIx = 0;
        _baseQ32 = ((uint)_buffer[0] << 24) | ((uint)_buffer[1] << 16) | ((uint)_buffer[2] << 8) | _buffer[3];
        _rangeQ16 = 0x0000FFFF;
        Error = 0;
    }

    /// <summary>Decodes one symbol using the cumulative distribution slice that starts at <paramref name="start"/>.</summary>
    public int Decode(int[] prob, int start, int probIx)
    {
        if (Error != 0)
            return 0;

        var rangeQ16 = _rangeQ16;
        var baseQ32 = _baseQ32;
        var bufferIx = _bufferIx;
        var highQ16 = (uint)prob[start + probIx];
        var lowQ16 = highQ16;
        var baseTmp = unchecked(rangeQ16 * highQ16);
        if (baseTmp > baseQ32)
        {
            while (true)
            {
                if (probIx <= 0)
                {
                    Error = ErrorCdfOutOfRange;
                    return 0;
                }
                lowQ16 = (uint)prob[start + --probIx];
                baseTmp = unchecked(rangeQ16 * lowQ16);
                if (baseTmp <= baseQ32)
                    break;
                highQ16 = lowQ16;
                if (highQ16 == 0)
                {
                    Error = ErrorCdfOutOfRange;
                    return 0;
                }
            }
        }
        else
        {
            while (true)
            {
                if (start + probIx + 1 >= prob.Length)
                {
                    Error = ErrorCdfOutOfRange;
                    return 0;
                }
                lowQ16 = highQ16;
                highQ16 = (uint)prob[start + ++probIx];
                baseTmp = unchecked(rangeQ16 * highQ16);
                if (baseTmp > baseQ32)
                {
                    probIx--;
                    break;
                }
                if (highQ16 == 0xFFFF)
                {
                    Error = ErrorCdfOutOfRange;
                    return 0;
                }
            }
        }

        var symbol = probIx;
        baseQ32 = unchecked(baseQ32 - (rangeQ16 * lowQ16));
        var rangeQ32 = unchecked(rangeQ16 * (highQ16 - lowQ16));

        if ((rangeQ32 & 0xFF000000) != 0)
        {
            rangeQ16 = rangeQ32 >> 16;
        }
        else
        {
            if ((rangeQ32 & 0xFFFF0000) != 0)
            {
                rangeQ16 = rangeQ32 >> 8;
                if ((baseQ32 >> 24) != 0)
                {
                    Error = ErrorNormalizationFailed;
                    return 0;
                }
            }
            else
            {
                rangeQ16 = rangeQ32;
                if ((baseQ32 >> 16) != 0)
                {
                    Error = ErrorNormalizationFailed;
                    return 0;
                }
                baseQ32 <<= 8;
                if (bufferIx < _bufferLength)
                    baseQ32 |= _buffer[4 + bufferIx++];
            }
            baseQ32 <<= 8;
            if (bufferIx < _bufferLength)
                baseQ32 |= _buffer[4 + bufferIx++];
        }

        if (rangeQ16 == 0)
        {
            Error = ErrorZeroIntervalWidth;
            return 0;
        }

        _baseQ32 = baseQ32;
        _rangeQ16 = rangeQ16;
        _bufferIx = bufferIx;
        return symbol;
    }

    /// <summary>Number of bits the arithmetic stream has used so far.</summary>
    public int BitLength() => (_bufferIx << 3) + SilkMath.Clz32((int)(_rangeQ16 - 1)) - 14;

    /// <summary>Whole bytes used by the arithmetic stream so far.</summary>
    public int BytesUsed() => (BitLength() + 7) >> 3;

    /// <summary>Checks that the unused bits in the final stream byte are all set to one.</summary>
    public void CheckAfterDecoding()
    {
        var bitsInStream = BitLength();
        var nBytes = (bitsInStream + 7) >> 3;
        if (nBytes - 1 >= _bufferLength)
        {
            Error = ErrorDecoderCheckFailed;
            return;
        }
        if ((bitsInStream & 7) != 0)
        {
            var mask = 0xFF >> (bitsInStream & 7);
            if (nBytes > 0 && (_buffer[nBytes - 1] & mask) != mask)
                Error = ErrorDecoderCheckFailed;
        }
    }
}
