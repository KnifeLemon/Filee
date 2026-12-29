// Reads and writes Intelliquilter IQP quilting files.

using System.Buffers.Binary;
using System.Text;
using static Filee.Engines.Embroidery.EmbroideryHelpers;

namespace Filee.Engines.Embroidery.Formats;

/// <summary>IQP stores inch-based float32 coordinate segments in "StitchV2" blocks.</summary>
internal static class IqpFormat
{
    public static EmbroideryPattern Read(byte[] data)
    {
        if (data.Length < 24 || Encoding.Latin1.GetString(data, 0, 8) != "StitchV2")
            throw new InvalidDataException("IQP: invalid magic.");
        var stitches = new EmbroideryStitchBuffer();
        var pos = 24;
        double x = 0, y = 0;
        var firstBlock = true;
        while (pos <= data.Length - 8)
        {
            var typeId = ReadS32LE(data, pos);
            pos += 4;
            if (typeId == 2)
                break;
            var length = ReadS32LE(data, pos);
            pos += 4;
            if (typeId is 4 or 8)
            {
                if (length < 0 || length > data.Length - pos)
                    throw new InvalidDataException("IQP: block length out of bounds.");
                pos += length;
                continue;
            }
            if (typeId == 7)
            {
                var byteCount = (long)length * 2;
                if (length < 0 || byteCount > data.Length - pos)
                    throw new InvalidDataException("IQP: block length out of bounds.");
                if (!firstBlock)
                    stitches.Push(x, y, EmbroideryCommand.ColorChange);
                firstBlock = false;
                var floatCount = length / 2;
                for (var j = 0; j + 1 < floatCount; j += 2)
                {
                    var fx = BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(pos + j * 4, 4)) * TenthMmPerInch;
                    var fy = BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(pos + (j + 1) * 4, 4)) * -TenthMmPerInch;
                    if (!double.IsFinite(fx) || !double.IsFinite(fy))
                        continue;
                    x = fx;
                    y = fy;
                    stitches.Push(x, y, EmbroideryCommand.Stitch);
                }
                pos += (int)byteCount;
                continue;
            }
            if (length < 0 || length > data.Length - pos)
                throw new InvalidDataException("IQP: block length out of bounds.");
            pos += length;
        }
        stitches.Push(x, y, EmbroideryCommand.End);
        return new EmbroideryPattern(stitches.ToArray(), stitches.Count);
    }

    // Coordinate segments become typeId 7 blocks of inch-based float32 pairs.
    public static byte[] Write(EmbroideryPattern pattern, string? variant = null)
    {
        var buf = new EmbroideryByteWriter();
        buf.WriteString("StitchV2");
        buf.WritePadding(8, 0x20);
        buf.WritePadding(8);
        var segments = new List<List<(double X, double Y)>>();
        var current = new List<(double X, double Y)>();
        for (var i = 0; i < pattern.StitchCount; i++)
        {
            var idx = i * StitchStride;
            var command = (EmbroideryCommand)pattern.Stitches[idx + 2];
            if (command == EmbroideryCommand.End)
                break;
            if (command is EmbroideryCommand.ColorChange or EmbroideryCommand.Stop)
            {
                if (current.Count > 0)
                {
                    segments.Add(current);
                    current = [];
                }
            }
            else if (command is EmbroideryCommand.Stitch or EmbroideryCommand.Jump or EmbroideryCommand.Trim or EmbroideryCommand.SequinEject)
            {
                current.Add((pattern.Stitches[idx], pattern.Stitches[idx + 1]));
            }
        }
        if (current.Count > 0)
            segments.Add(current);

        foreach (var coords in segments)
        {
            buf.WriteS32LE(7);
            buf.WriteS32LE(4 * coords.Count);
            var bytes = new byte[8 * coords.Count];
            for (var i = 0; i < coords.Count; i++)
            {
                BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(i * 8, 4), (float)(coords[i].X / TenthMmPerInch));
                BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(i * 8 + 4, 4), (float)(-coords[i].Y / TenthMmPerInch));
            }
            buf.WriteBytes(bytes);
        }
        buf.WriteS32LE(2);
        buf.WriteS32LE(0);

        // TypeId 2 with zero length terminates the file.
        return buf.ToArray();
    }
}
