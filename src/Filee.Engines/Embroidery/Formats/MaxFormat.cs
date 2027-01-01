// Reads and writes Pfaff MAX embroidery files.

using static Filee.Engines.Embroidery.EmbroideryHelpers;

namespace Filee.Engines.Embroidery.Formats;

/// <summary>MAX stores absolute scaled 24-bit coordinates after a 213-byte header.</summary>
internal static class MaxFormat
{
    private const double MaxScale = 1.235;
    private const int HeaderOffset = 0xd5;

    public static EmbroideryPattern Read(byte[] data)
    {
        if (data.Length < HeaderOffset + 4)
            throw new InvalidDataException("MAX file too short.");
        var maxPossible = (data.Length - HeaderOffset - 4) / 8;
        var stitchCount = CheckedCount(ReadU32LE(data, HeaderOffset), maxPossible);
        if (stitchCount == 0)
            throw new InvalidDataException("MAX: design has no stitches.");
        var stitches = new EmbroideryStitchBuffer(Math.Max(1000, Math.Min(stitchCount, maxPossible) + 8));
        var pos = HeaderOffset + 4;
        double x = 0, y = 0;
        for (var i = 0; i < stitchCount; i++)
        {
            if (pos + 7 >= data.Length)
                break;
            x = ReadS24LE(data, pos) * MaxScale;
            pos += 4;
            y = ReadS24LE(data, pos) * MaxScale;
            pos += 4;
            stitches.Push(x, y, EmbroideryCommand.Stitch);
        }
        stitches.Push(x, y, EmbroideryCommand.End);
        return new EmbroideryPattern(stitches.ToArray(), stitches.Count, [new EmbroideryThread("#000000", "Color 1")]);
    }

    public static byte[] Write(EmbroideryPattern pattern, string? variant = null)
    {
        var buf = new EmbroideryByteWriter();
        buf.WritePadding(HeaderOffset);
        var count = 0;
        for (var i = 0; i < pattern.StitchCount; i++)
            if ((EmbroideryCommand)pattern.Stitches[i * StitchStride + 2] is EmbroideryCommand.Stitch or EmbroideryCommand.Jump or EmbroideryCommand.SequinEject)
                count++;
        buf.WriteU32LE(count);
        for (var i = 0; i < pattern.StitchCount; i++)
        {
            var idx = i * StitchStride;
            var command = (EmbroideryCommand)pattern.Stitches[idx + 2];
            if (command is not (EmbroideryCommand.Stitch or EmbroideryCommand.Jump or EmbroideryCommand.SequinEject))
                continue;

            // Absolute coordinates convert from tenths of mm by dividing by MaxScale.
            var rawX = RoundInt(pattern.Stitches[idx] / MaxScale);
            var rawY = RoundInt(pattern.Stitches[idx + 1] / MaxScale);
            buf.WriteU24LE(EmbroideryWriterHelpers.EncodeSigned24(rawX));
            buf.WriteU8(0);

            // Y is already up in MAX, unlike the other Pfaff formats.
            buf.WriteU24LE(EmbroideryWriterHelpers.EncodeSigned24(rawY));
            buf.WriteU8(0);
        }
        return buf.ToArray(); // No trailer follows the absolute records.
    }
}
