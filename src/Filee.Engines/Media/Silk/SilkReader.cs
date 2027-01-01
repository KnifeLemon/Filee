// SILK v3 stream container: accepts the standard and WeChat headers (including an AMR prefix) and reads the
// two-byte little-endian length-prefixed packets, stopping at an end marker or a cut-short tail.

using Filee.Core.Conversion;

namespace Filee.Engines.Media.Silk;

internal sealed class SilkReader : IDisposable
{
    private const int MaxPayloadBytes = 1024;
    private static readonly byte[] Magic = "#!SILK_V3"u8.ToArray();

    private readonly FileStream _stream;
    private readonly byte[] _lengthBytes = new byte[2];
    private bool _finished;

    public SilkReader(string path)
    {
        _stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 15, FileOptions.SequentialScan);
        try
        {
            ReadHeader();
        }
        catch
        {
            _stream.Dispose();
            throw;
        }
    }

    /// <summary>True when the stream ended inside a length or payload, after all complete packets were read.</summary>
    public bool Truncated { get; private set; }

    /// <summary>Fraction of the input file read so far, for progress reporting.</summary>
    public double Progress => _stream.Length == 0 ? 0 : Math.Clamp((double)_stream.Position / _stream.Length, 0, 1);

    /// <summary>Returns the next packet payload, an empty array for a zero-length frame, or null at the end.</summary>
    public byte[]? Next()
    {
        if (_finished)
            return null;
        var lengthRead = ReadFully(_lengthBytes, 2);
        if (lengthRead == 0)
        {
            _finished = true;
            return null;
        }
        if (lengthRead < 2)
        {
            Truncated = true;
            _finished = true;
            return null;
        }
        var length = (short)(_lengthBytes[0] | (_lengthBytes[1] << 8));
        if (length < 0)
        {
            _finished = true;
            return null;
        }
        if (length > MaxPayloadBytes)
            throw new ConversionRefusedException("error.silk_damaged");
        if (length == 0)
            return [];
        var payload = new byte[length];
        if (ReadFully(payload, length) < length)
        {
            Truncated = true;
            _finished = true;
            return null;
        }
        return payload;
    }

    public void Dispose() => _stream.Dispose();

    private void ReadHeader()
    {
        var head = new byte[24];
        var read = ReadFully(head, head.Length);
        var pos = 0;
        if (read >= 6 && head.AsSpan(0, 6).SequenceEqual("#!AMR\n"u8))
            pos = 6;
        if (pos < read && head[pos] == 0x02)
            pos++;
        if (read - pos < Magic.Length || !head.AsSpan(pos, Magic.Length).SequenceEqual(Magic))
            throw new ConversionRefusedException("error.silk_not_silk");
        _stream.Position = pos + Magic.Length;
    }

    private int ReadFully(byte[] buffer, int count)
    {
        var total = 0;
        while (total < count)
        {
            var got = _stream.Read(buffer, total, count - total);
            if (got == 0)
                break;
            total += got;
        }
        return total;
    }
}
