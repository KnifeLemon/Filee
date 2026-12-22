// Janome JEF writer: the 116-byte header, thread table and two-byte stitch records the reader decodes.

using System.Globalization;
using System.Text;

namespace Filee.Engines.Vector;

internal static class JefWriter
{
    /// <summary>The thread table starts here; the stitch data follows it.</summary>
    private const int ThreadTable = 116;

    /// <summary>Largest step one record carries on each axis.</summary>
    private const int MaxDelta = 127;

    /// <summary>The design as a JEF file, its thread colours mapped to Janome's chart.</summary>
    public static byte[] Write(EmbroiderySource source)
    {
        // The machine starts at the middle of the hoop, and the header states the design as half its size to each side
        // of it, so the design's middle has to be at (0, 0).
        var (minX, minY, maxX, maxY) = EmbroideryPath.Bounds(source);
        var width = maxX - minX;
        var height = maxY - minY;
        var halfWidth = (width + 1) / 2;
        var halfHeight = (height + 1) / 2;
        source = EmbroideryPath.Moved(source, -halfWidth - minX, -halfHeight - minY);

        var path = EmbroideryPath.Build(source);
        var colors = EmbroideryPath.UsedColors(source, path);
        using var stitches = new MemoryStream();
        var pointCount = WriteStitches(stitches, path);
        var stitchOffset = ThreadTable + colors.Count * 8;

        using var output = new MemoryStream();
        using var writer = new BinaryWriter(output, Encoding.ASCII, leaveOpen: true);
        writer.Write(stitchOffset);
        writer.Write(0x14);
        writer.Write(Encoding.ASCII.GetBytes(DateTime.Now.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture)));
        writer.Write((byte)0);
        writer.Write((byte)0);
        writer.Write(colors.Count);
        writer.Write(pointCount);
        writer.Write(HoopSize(width, height));
        writer.Write(halfWidth);
        writer.Write(halfHeight);
        writer.Write(halfWidth);
        writer.Write(halfHeight);
        WriteHoopEdge(writer, 550 - halfWidth, 550 - halfHeight);
        WriteHoopEdge(writer, 250 - halfWidth, 250 - halfHeight);
        WriteHoopEdge(writer, 700 - halfWidth, 1000 - halfHeight);
        WriteHoopEdge(writer, 700 - halfWidth, 1000 - halfHeight);
        foreach (var color in colors)
            writer.Write(EmbroideryColors.Nearest(color, JefEmbroidery.ThreadChart));
        for (var i = 0; i < colors.Count; i++)
            writer.Write(0x0D);
        writer.Flush();

        stitches.Position = 0;
        stitches.CopyTo(output);
        return output.ToArray();
    }

    /// <summary>Janome's hoop code for a design of this size, in 0.1 mm.</summary>
    private static int HoopSize(int width, int height)
    {
        if (width < 500 && height < 500)
            return 1; // 50 × 50
        if (width < 1260 && height < 1100)
            return 3; // 126 × 110
        if (width < 1400 && height < 2000)
            return 2; // 140 × 200
        if (width < 2000 && height < 2000)
            return 4; // 200 × 200
        return 0; // 110 × 110
    }

    private static void WriteHoopEdge(BinaryWriter writer, int xEdge, int yEdge)
    {
        if (Math.Min(xEdge, yEdge) >= 0)
        {
            writer.Write(xEdge);
            writer.Write(yEdge);
            writer.Write(xEdge);
            writer.Write(yEdge);
        }
        else
        {
            for (var i = 0; i < 4; i++)
                writer.Write(-1);
        }
    }

    /// <summary>
    /// Writes the stitch records, returning how many points the header counts: one for a stitch and for the end, two for
    /// a jump and a colour change, which take a command and a move.
    /// </summary>
    private static int WriteStitches(MemoryStream output, List<(int X, int Y, EmbroideryMove Move)> path)
    {
        var count = 0;
        int x = 0, y = 0;
        foreach (var (nextX, nextY, move) in path)
        {
            var dx = nextX - x;
            var dy = nextY - y;
            switch (move)
            {
                case EmbroideryMove.Stitch:
                    count += WriteSplit(output, dx, dy, []);
                    break;
                case EmbroideryMove.Jump:
                    if (dx != 0 || dy != 0)
                        count += WriteSplit(output, dx, dy, [0x80, 0x02]);
                    break;
                case EmbroideryMove.ColorChange:
                    count += WriteSplit(output, dx, dy, [0x80, 0x01]);
                    break;
                case EmbroideryMove.End:
                    output.Write([0x80, 0x10]);
                    return count + 1;
            }
            (x, y) = (nextX, nextY);
        }
        output.Write([0x80, 0x10]);
        return count + 1;
    }

    /// <summary>
    /// One move split into records no larger than <see cref="MaxDelta"/>: intermediate records are jumps, and the
    /// last one carries <paramref name="prefix"/> (nothing for a plain stitch). Returns the points they count as.
    /// </summary>
    private static int WriteSplit(MemoryStream output, int dx, int dy, byte[] prefix)
    {
        var maxAbs = Math.Max(Math.Abs(dx), Math.Abs(dy));
        var steps = Math.Max(1, (maxAbs + MaxDelta - 1) / MaxDelta);
        int previousX = 0, previousY = 0;
        for (var step = 1; step <= steps; step++)
        {
            var currentX = (int)Math.Round(dx * (double)step / steps);
            var currentY = (int)Math.Round(dy * (double)step / steps);
            if (step < steps)
                output.Write([0x80, 0x02]);
            else
                output.Write(prefix);
            output.WriteByte((byte)((currentX - previousX) & 0xFF));
            output.WriteByte((byte)((currentY - previousY) & 0xFF));
            (previousX, previousY) = (currentX, currentY);
        }
        return (steps - 1) * 2 + (prefix.Length > 0 ? 2 : 1);
    }
}
