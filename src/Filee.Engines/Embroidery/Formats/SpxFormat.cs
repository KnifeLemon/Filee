// Reads and writes Singer SPX embroidery files.

using static Filee.Engines.Embroidery.EmbroideryHelpers;

namespace Filee.Engines.Embroidery.Formats;

/// <summary>SPX stores nine-byte absolute delta records after a fixed 0x11E header.</summary>
internal static class SpxFormat
{
    private const int HeaderSkip = 0x11e;

    public static EmbroideryPattern Read(byte[] data)
    {
        RequireZeroHeader(data, HeaderSkip);
        if (data.Length <= HeaderSkip + 9 || (data.Length - HeaderSkip) % 9 != 0)
            throw new InvalidDataException("SPX: invalid record stream.");
        var stitches = new EmbroideryStitchBuffer(Math.Max(1000, (int)Math.Ceiling((data.Length - HeaderSkip) / 9.0 * 1.1)));
        var pos = HeaderSkip;
        int x = 0, y = 0;
        while (pos + 8 < data.Length)
        {
            pos += 2;
            var dyRaw = -ReadS16BE(data, pos);
            pos += 2;
            var dx = ReadS16BE(data, pos);
            pos += 2;
            var correction = ReadS8(data, pos);
            pos += 3;
            x += dx;
            y += dyRaw - correction;
            stitches.Push(x, y, EmbroideryCommand.Stitch);
        }
        stitches.Push(x, y, EmbroideryCommand.End);
        return new EmbroideryPattern(stitches.ToArray(), stitches.Count);
    }

    public static byte[] Write(EmbroideryPattern pattern, string? variant = null)
    {
        var buf = new EmbroideryByteWriter();
        buf.WritePadding(HeaderSkip);
        int xx = 0, yy = 0;
        for (var i = 0; i < pattern.StitchCount; i++)
        {
            var idx = i * StitchStride;
            var x = RoundInt(pattern.Stitches[idx]);
            var y = RoundInt(pattern.Stitches[idx + 1]);
            var command = (EmbroideryCommand)pattern.Stitches[idx + 2];
            if (command == EmbroideryCommand.End)
                break;
            if (command is not (EmbroideryCommand.Stitch or EmbroideryCommand.Jump or EmbroideryCommand.SequinEject))
                continue;
            var dx = x - xx;
            var dy = y - yy;

            // Nine-byte records hold two ignored bytes, -dy, dx, a zero correction and two pad bytes.
            buf.WriteBytes([0x00, 0x00]);
            buf.WriteU16BE(-dy & 0xffff);
            buf.WriteU16BE(dx & 0xffff);
            buf.WriteBytes([0x00, 0x00, 0x00]);
            xx = x;
            yy = y;
        }

        // EOF ends the stitch stream; no explicit terminator exists.
        return buf.ToArray();
    }
}
