// Tajima DST writer: the 512-byte text header and 3-byte stitch records the reader decodes.

using System.Text;

namespace Filee.Engines.Vector;

internal static class DstWriter
{
    private const int HeaderSize = 512;

    /// <summary>Largest step one record carries on each axis.</summary>
    private const int MaxDelta = 121;

    /// <summary>The design as a DST file, with its name in the header.</summary>
    public static byte[] Write(EmbroiderySource source)
    {
        var path = EmbroideryPath.Build(source);
        using var records = new MemoryStream();
        WriteRecords(records, path);

        using var output = new MemoryStream(HeaderSize + (int)records.Length);
        WriteHeader(output, source, path, (int)(records.Length / 3));
        records.Position = 0;
        records.CopyTo(output);
        return output.ToArray();
    }

    private static void WriteHeader(MemoryStream output, EmbroiderySource source, List<(int X, int Y, EmbroideryMove Move)> path, int recordCount)
    {
        var (minX, minY, maxX, maxY) = EmbroideryPath.Bounds(source);
        var colorChanges = path.Count(p => p.Move == EmbroideryMove.ColorChange);
        int lastX = 0, lastY = 0;
        for (var i = path.Count - 1; i >= 0; i--)
        {
            if (path[i].Move is not (EmbroideryMove.Stitch or EmbroideryMove.Jump))
                continue;
            (lastX, lastY) = (path[i].X, path[i].Y);
            break;
        }

        static string Field(int value, int width) =>
            Math.Clamp(value, 0, (int)Math.Pow(10, width) - 1).ToString().PadLeft(width);
        static string Signed(int value) => $"{(value >= 0 ? '+' : '-')}{Field(Math.Abs(value), 5)}";
        var safeName = source.Name.Replace('\r', ' ').Replace('\n', ' ');
        var header = new StringBuilder()
            .Append($"LA:{safeName[..Math.Min(16, safeName.Length)].PadRight(16)}\r")
            .Append($"ST:{Field(recordCount, 7)}\r")
            .Append($"CO:{Field(colorChanges, 3)}\r")
            .Append($"+X:{Field(maxX, 5)}\r")
            .Append($"-X:{Field(-minX, 5)}\r")
            .Append($"+Y:{Field(maxY, 5)}\r")
            .Append($"-Y:{Field(-minY, 5)}\r")
            .Append($"AX:{Signed(lastX)}\r")
            .Append($"AY:{Signed(lastY)}\r")
            .Append("MX:+    0\r")
            .Append("MY:+    0\r")
            .Append("PD:******\r")
            .ToString();

        output.Write(Encoding.ASCII.GetBytes(header));
        output.WriteByte(0x1A);
        while (output.Position < HeaderSize)
            output.WriteByte(0x20);
    }

    private static void WriteRecords(Stream output, List<(int X, int Y, EmbroideryMove Move)> path)
    {
        int x = 0, y = 0;
        foreach (var (nextX, nextY, move) in path)
        {
            var dx = nextX - x;
            var dy = nextY - y;
            switch (move)
            {
                case EmbroideryMove.Stitch:
                    WriteDelta(output, dx, dy, jump: false);
                    break;
                case EmbroideryMove.Jump:
                    if (dx != 0 || dy != 0)
                        WriteDelta(output, dx, dy, jump: true);
                    break;
                case EmbroideryMove.ColorChange:
                    if (dx != 0 || dy != 0)
                        WriteDelta(output, dx, dy, jump: true);
                    output.Write([0x00, 0x00, 0xC3]);
                    break;
                case EmbroideryMove.End:
                    output.Write([0x00, 0x00, 0xF3]);
                    return;
            }
            (x, y) = (nextX, nextY);
        }
        output.Write([0x00, 0x00, 0xF3]);
    }

    /// <summary>A move split into records no larger than <see cref="MaxDelta"/>; only the last is a stitch.</summary>
    private static void WriteDelta(Stream output, int dx, int dy, bool jump)
    {
        var maxAbs = Math.Max(Math.Abs(dx), Math.Abs(dy));
        var steps = maxAbs <= MaxDelta ? 1 : (maxAbs + MaxDelta - 1) / MaxDelta;
        int previousX = 0, previousY = 0;
        for (var step = 1; step <= steps; step++)
        {
            var currentX = (int)Math.Round(dx * (double)step / steps);
            var currentY = (int)Math.Round(dy * (double)step / steps);
            output.Write(Encode(currentX - previousX, currentY - previousY, step < steps || jump));
            (previousX, previousY) = (currentX, currentY);
        }
    }

    /// <summary>One record: balanced ternary of each axis in the bits the reader looks at.</summary>
    private static byte[] Encode(int x, int y, bool jump)
    {
        int b0 = 0, b1 = 0, b2 = 0x03;
        if (jump)
            b2 |= 0x80;

        if (x > 40) { b2 |= 0x04; x -= 81; }
        if (x < -40) { b2 |= 0x08; x += 81; }
        if (x > 13) { b1 |= 0x04; x -= 27; }
        if (x < -13) { b1 |= 0x08; x += 27; }
        if (x > 4) { b0 |= 0x04; x -= 9; }
        if (x < -4) { b0 |= 0x08; x += 9; }
        if (x > 1) { b1 |= 0x01; x -= 3; }
        if (x < -1) { b1 |= 0x02; x += 3; }
        if (x > 0) { b0 |= 0x01; x -= 1; }
        if (x < 0) { b0 |= 0x02; x += 1; }

        if (y > 40) { b2 |= 0x20; y -= 81; }
        if (y < -40) { b2 |= 0x10; y += 81; }
        if (y > 13) { b1 |= 0x20; y -= 27; }
        if (y < -13) { b1 |= 0x10; y += 27; }
        if (y > 4) { b0 |= 0x20; y -= 9; }
        if (y < -4) { b0 |= 0x10; y += 9; }
        if (y > 1) { b1 |= 0x80; y -= 3; }
        if (y < -1) { b1 |= 0x40; y += 3; }
        if (y > 0) { b0 |= 0x80; y -= 1; }
        if (y < 0) { b0 |= 0x40; y += 1; }

        return [(byte)b0, (byte)b1, (byte)b2];
    }
}
