// Brother PES writer: the PES header, the PEC header and stitch block, and blank thumbnails.

using System.Text;

namespace Filee.Engines.Vector;

internal static class PesWriter
{
    private const int IconStride = 6;
    private const int IconHeight = 38;
    private const int IconBytes = IconStride * IconHeight;

    private const int JumpCode = 0x10;

    private const int MaxPecDelta = 2047;

    /// <summary>The design as a PES v1 file, its thread colours mapped to Brother's PEC chart.</summary>
    public static byte[] Write(EmbroiderySource source)
    {
        var path = EmbroideryPath.Build(source);
        var colors = EmbroideryPath.UsedColors(source, path);

        using var block = new MemoryStream();
        WriteBlock(block, path, EmbroideryPath.Bounds(source));

        using var output = new MemoryStream();
        output.Write("#PES0001"u8);
        WriteU32(output, 0x16);
        output.Write(new byte[10]);
        WritePecHeader(output, source.Name, colors);
        block.Position = 0;
        block.CopyTo(output);
        output.Write(new byte[(1 + colors.Count) * IconBytes]);
        return output.ToArray();
    }

    private static void WritePecHeader(Stream output, string name, List<string> colors)
    {
        var safeName = new string(name.Where(char.IsAsciiLetterOrDigit).Take(8).ToArray());
        output.Write(Encoding.ASCII.GetBytes($"LA:{safeName.PadRight(16)}\r"));
        output.Write("            "u8); // 12 spaces, as below
        output.WriteByte(0xFF);
        output.WriteByte(0x00);
        output.WriteByte(IconStride);
        output.WriteByte(IconHeight);
        output.Write("            "u8);

        var count = Math.Min(colors.Count, 255);
        if (count > 0)
        {
            output.WriteByte((byte)(count - 1));
            for (var i = 0; i < count; i++)
                output.WriteByte((byte)EmbroideryColors.Nearest(colors[i], PesEmbroidery.ThreadChart));
            for (var i = count; i < 463; i++)
                output.WriteByte(0x20);
        }
        else
        {
            output.Write([0x64, 0x20, 0x00, 0x20, 0x00, 0x20, 0x20, 0x20, 0xFF]);
            output.Write(new byte[455]); // the header stays 512 bytes
        }
    }

    private static void WriteBlock(MemoryStream block, List<(int X, int Y, EmbroideryMove Move)> path,
        (int MinX, int MinY, int MaxX, int MaxY) bounds)
    {
        var start = (int)block.Position;
        block.WriteByte(0x00);
        block.WriteByte(0x00);
        var lengthOffset = (int)block.Position;
        WriteU24(block, 0);
        block.Write([0x31, 0xFF, 0xF0]);

        var (minX, minY, maxX, maxY) = bounds;
        WriteU16(block, Math.Clamp(maxX - minX, 0, ushort.MaxValue));
        WriteU16(block, Math.Clamp(maxY - minY, 0, ushort.MaxValue));
        WriteU16(block, 0x01E0);
        WriteU16(block, 0x01B0);

        // Positions the design in the hoop: file coordinates are (x, -y), so the box starts at (-minX, maxY).
        WriteJump(block, -minX, maxY);
        WriteStitches(block, path);

        var length = (int)block.Position - start;
        block.Position = lengthOffset;
        WriteU24(block, length);
        block.Position = block.Length;
    }

    private static void WriteStitches(Stream output, List<(int X, int Y, EmbroideryMove Move)> path)
    {
        int x = 0, y = 0;
        var colorTwo = true;
        foreach (var (nextX, nextY, move) in path)
        {
            var dx = nextX - x;
            var dy = -(nextY - y);
            switch (move)
            {
                case EmbroideryMove.Stitch:
                    WriteStitch(output, dx, dy);
                    break;
                case EmbroideryMove.Jump:
                    WriteJump(output, dx, dy);
                    break;
                case EmbroideryMove.ColorChange:
                    if (dx != 0 || dy != 0)
                        WriteJump(output, dx, dy);
                    output.Write([0xFE, 0xB0, (byte)(colorTwo ? 0x02 : 0x01)]);
                    colorTwo = !colorTwo;
                    break;
                case EmbroideryMove.End:
                    output.Write([0xFF, 0x00]);
                    return;
            }
            (x, y) = (nextX, nextY);
        }
    }

    private static void WriteStitch(Stream output, int dx, int dy) => WriteSplit(output, dx, dy, isLong: false, 0);

    private static void WriteJump(Stream output, int dx, int dy) => WriteSplit(output, dx, dy, isLong: true, JumpCode);

    /// <summary>A move split into 12-bit pieces, the last one in the requested form and with its flag.</summary>
    private static void WriteSplit(Stream output, int dx, int dy, bool isLong, int flag)
    {
        var remX = dx;
        var remY = dy;
        while (Math.Abs(remX) > MaxPecDelta || Math.Abs(remY) > MaxPecDelta)
        {
            var stepX = Math.Clamp(remX, -MaxPecDelta, MaxPecDelta);
            var stepY = Math.Clamp(remY, -MaxPecDelta, MaxPecDelta);
            WriteValue(output, stepX, isLong: true, flag);
            WriteValue(output, stepY, isLong: true, flag);
            remX -= stepX;
            remY -= stepY;
        }
        WriteValue(output, remX, isLong, flag);
        WriteValue(output, remY, isLong, flag);
    }

    /// <summary>One coordinate: 7 bits in one byte, or 12 bits with the long flag in two.</summary>
    private static void WriteValue(Stream output, int value, bool isLong, int flag)
    {
        if (!isLong && value is >= -64 and <= 63)
        {
            output.WriteByte((byte)(value & 0x7F));
            return;
        }
        var encoded = (value & 0x0FFF) | 0x8000 | (flag << 8);
        output.WriteByte((byte)((encoded >> 8) & 0xFF));
        output.WriteByte((byte)(encoded & 0xFF));
    }

    private static void WriteU16(Stream output, int value)
    {
        output.WriteByte((byte)value);
        output.WriteByte((byte)(value >> 8));
    }

    private static void WriteU24(Stream output, int value)
    {
        output.WriteByte((byte)value);
        output.WriteByte((byte)(value >> 8));
        output.WriteByte((byte)(value >> 16));
    }

    private static void WriteU32(Stream output, int value)
    {
        output.WriteByte((byte)value);
        output.WriteByte((byte)(value >> 8));
        output.WriteByte((byte)(value >> 16));
        output.WriteByte((byte)(value >> 24));
    }
}
