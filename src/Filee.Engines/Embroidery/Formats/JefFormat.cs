// Janome JEF reader and writer.

using static Filee.Engines.Embroidery.EmbroideryHelpers;
using static Filee.Engines.Embroidery.EmbroideryStitchTools;

namespace Filee.Engines.Embroidery.Formats;

/// <summary>Janome JEF: 116-byte header, colour table and signed 8-bit delta records.</summary>
internal static class JefFormat
{
    private const int ThreadTable = 116;
    private const int MaxThreads = 256;
    private const int MaxThreadNumber = 0xFFFF;

    public static EmbroideryPattern Read(byte[] data)
    {
        if (data.Length < ThreadTable)
            throw new InvalidDataException("The file isn't a Janome JEF embroidery design (it is shorter than its header).");
        var stitchOffset = ReadS32LE(data, 0);
        var countColors = ReadS32LE(data, 24);
        if (countColors is < 0 or > MaxThreads || stitchOffset < ThreadTable + countColors * 4 || stitchOffset >= data.Length)
            throw new InvalidDataException("The file isn't a Janome JEF embroidery design (its header doesn't add up).");
        var threads = new List<EmbroideryThread?>();
        var offset = ThreadTable;
        for (var i = 0; i < countColors; i++)
        {
            // Some writers store the number negated; anything far outside the chart isn't a thread number.
            var entry = ReadS32LE(data, offset);
            if (entry is < -MaxThreadNumber or > MaxThreadNumber)
                throw new InvalidDataException("The file isn't a Janome JEF embroidery design (a thread number is out of range).");
            var index = Math.Abs(entry);
            offset += 4;
            threads.Add(index == 0 ? null : EmbroideryPalettes.Jef[index % EmbroideryPalettes.Jef.Length]);
        }

        var buf = new EmbroideryStitchBuffer(Math.Max(1000, ((data.Length - stitchOffset) / 2 + 1) * 11 / 10));
        var x = 0;
        var y = 0;
        var colorIndex = 1;
        var pos = stitchOffset;
        while (pos + 1 < data.Length)
        {
            var b0 = data[pos];
            var b1 = data[pos + 1];
            pos += 2;
            if (b0 != 0x80)
            {
                x += unchecked((sbyte)b0);
                y -= unchecked((sbyte)b1);
                buf.Push(x, y, EmbroideryCommand.Stitch);
                continue;
            }
            var ctrl = b1;
            if (pos + 1 >= data.Length)
                break;
            var dx = unchecked((sbyte)data[pos]);
            var dy = -unchecked((sbyte)data[pos + 1]);
            pos += 2;
            if (ctrl == 0x02)
            {
                x += dx;
                y += dy;
                buf.Push(x, y, EmbroideryCommand.Jump);
                continue;
            }
            if (ctrl == 0x01)
            {
                x += dx;
                y += dy;
                if (colorIndex < threads.Count && threads[colorIndex] is null)
                {
                    buf.Push(x, y, EmbroideryCommand.Stop);
                    threads.RemoveAt(colorIndex);
                }
                else
                {
                    buf.Push(x, y, EmbroideryCommand.ColorChange);
                    colorIndex++;
                }
                continue;
            }
            break; // 0x10 End, or unknown control
        }
        buf.Push(x, y, EmbroideryCommand.End);

        var coalesced = CoalesceSplitLongStitches(buf.ToArray(), buf.Count, 127);
        var processed = InterpolateTrims(coalesced.Data, coalesced.Count, null, 30, true);
        var cleanThreads = threads.Where(t => t is not null).Select(t => t!).ToList();
        return new EmbroideryPattern(processed.Data, processed.Count, cleanThreads,
            new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase));
    }

    private const int MaxJefDelta = 127;

    private static void WriteJefSplit(EmbroideryByteWriter buf, int dx, int dy, byte[] prefix)
    {
        var steps = Math.Max(1, (Math.Max(Math.Abs(dx), Math.Abs(dy)) + MaxJefDelta - 1) / MaxJefDelta);
        int prevX = 0, prevY = 0;
        for (var idx = 1; idx <= steps; idx++)
        {
            var curX = RoundInt(dx * (double)idx / steps);
            var curY = RoundInt(dy * (double)idx / steps);
            buf.WriteBytes(idx < steps ? [0x80, 0x02] : prefix);
            buf.WriteU8((curX - prevX) & 0xff);
            buf.WriteU8(-(curY - prevY) & 0xff);
            (prevX, prevY) = (curX, curY);
        }
    }

    private static int HoopSize(int width, int height)
    {
        if (width < 500 && height < 500) return 1;
        if (width < 1260 && height < 1100) return 3;
        if (width < 1400 && height < 2000) return 2;
        if (width < 2000 && height < 2000) return 4;
        return 0;
    }

    private static void WriteHoopEdge(EmbroideryByteWriter buf, int xEdge, int yEdge)
    {
        if (Math.Min(xEdge, yEdge) >= 0)
        {
            buf.WriteS32LE(xEdge);
            buf.WriteS32LE(yEdge);
            buf.WriteS32LE(xEdge);
            buf.WriteS32LE(yEdge);
        }
        else
        {
            for (var i = 0; i < 4; i++)
                buf.WriteS32LE(-1);
        }
    }

    private static int SplitCount(int dx, int dy)
    {
        var steps = 1;
        while (Math.Abs(dx) > MaxJefDelta || Math.Abs(dy) > MaxJefDelta)
        {
            var px = Math.Clamp(dx, -MaxJefDelta, MaxJefDelta);
            var py = Math.Clamp(dy, -MaxJefDelta, MaxJefDelta);
            steps++;
            dx -= px;
            dy -= py;
        }
        return steps;
    }

    public static byte[] Write(EmbroideryPattern pattern, string? variant = null)
    {
        var buf = new EmbroideryByteWriter(16384);
        var stitches = pattern.Stitches;
        var stitchCount = pattern.StitchCount;
        var threads = pattern.Threads;
        var bounds = pattern.Bounds;

        var colorCount = 0;
        var seenFirstStitch = false;
        for (var i = 0; i < stitchCount; i++)
        {
            var cmd = (EmbroideryCommand)stitches[i * StitchStride + 2];
            if (!seenFirstStitch && cmd == EmbroideryCommand.Stitch)
            {
                colorCount = 1;
                seenFirstStitch = true;
            }
            if (cmd is EmbroideryCommand.ColorChange or EmbroideryCommand.Stop)
                colorCount++;
        }
        if (colorCount == 0)
            colorCount = 1;

        // Simulate the write loop to pre-calculate the header point count.
        var pointCount = 0;
        int scanX = 0, scanY = 0;
        var ended = false;
        for (var i = 0; i < stitchCount; i++)
        {
            var idx = i * StitchStride;
            var x = RoundInt(stitches[idx]);
            var y = RoundInt(stitches[idx + 1]);
            var cmd = (EmbroideryCommand)stitches[idx + 2];
            var dx = x - scanX;
            var dy = y - scanY;
            switch (cmd)
            {
                case EmbroideryCommand.Stitch:
                case EmbroideryCommand.Jump:
                case EmbroideryCommand.ColorChange:
                case EmbroideryCommand.Stop:
                case EmbroideryCommand.SequinEject:
                    if (cmd != EmbroideryCommand.Jump || dx != 0 || dy != 0)
                        pointCount += SplitCount(dx, dy);
                    if (cmd is EmbroideryCommand.ColorChange or EmbroideryCommand.Stop && (dx != 0 || dy != 0))
                        pointCount++; // its move is a record of its own
                    scanX = x;
                    scanY = y;
                    break;
                case EmbroideryCommand.Trim:
                case EmbroideryCommand.SequinMode:
                    break;
                case EmbroideryCommand.End:
                    pointCount++;
                    ended = true;
                    i = stitchCount;
                    break;
            }
        }
        if (!ended)
            pointCount++;

        var designWidth = RoundInt(bounds.MaxX - bounds.MinX);
        var designHeight = RoundInt(bounds.MaxY - bounds.MinY);
        var halfWidth = RoundInt(designWidth / 2.0);
        var halfHeight = RoundInt(designHeight / 2.0);

        var paletteCopy = new List<EmbroideryThread?>(EmbroideryPalettes.Jef);
        var jefColors = new List<int>();
        int? lastIdx = null;
        EmbroideryThread? lastThread = null;
        var threadIndex = 0;
        var colorToggled = false;
        for (var i = 0; i < stitchCount; i++)
        {
            var cmd = (EmbroideryCommand)stitches[i * StitchStride + 2];
            if (cmd == EmbroideryCommand.ColorChange || threadIndex == 0)
            {
                var thread = threadIndex < threads.Count ? threads[threadIndex]
                    : new EmbroideryThread("#000000", "Black");
                threadIndex++;
                var idx = EmbroideryWriterHelpers.NearestPaletteIndex(thread, paletteCopy, 1);
                if (lastIdx is { } prev && idx == prev && !ReferenceEquals(thread, lastThread))
                {
                    var saved = paletteCopy[prev];
                    paletteCopy[prev] = null;
                    idx = EmbroideryWriterHelpers.NearestPaletteIndex(thread, paletteCopy, 1);
                    paletteCopy[prev] = saved;
                }
                jefColors.Add(idx);
                lastIdx = idx;
                lastThread = thread;
                colorToggled = false;
            }
            if (cmd == EmbroideryCommand.Stop)
            {
                colorToggled = !colorToggled;
                jefColors.Add(colorToggled ? 0 : (lastIdx ?? 0));
            }
        }
        while (jefColors.Count < colorCount)
            jefColors.Add(0);

        var stitchOffset = 0x74 + colorCount * 8;
        buf.WriteU32LE(stitchOffset);
        buf.WriteU32LE(0x14);
        var now = DateTime.Now;
        buf.WriteString($"{now:yyyy}{now:MM}{now:dd}{now:HH}{now:mm}{now:ss}");
        buf.WriteU8(0x00);
        buf.WriteU8(0x00);
        buf.WriteS32LE(colorCount);
        buf.WriteS32LE(pointCount);
        buf.WriteS32LE(HoopSize(designWidth, designHeight));
        buf.WriteS32LE(halfWidth);
        buf.WriteS32LE(halfHeight);
        buf.WriteS32LE(halfWidth);
        buf.WriteS32LE(halfHeight);
        WriteHoopEdge(buf, 550 - halfWidth, 550 - halfHeight);
        WriteHoopEdge(buf, 250 - halfWidth, 250 - halfHeight);
        WriteHoopEdge(buf, 700 - halfWidth, 1000 - halfHeight);
        WriteHoopEdge(buf, 700 - halfWidth, 1000 - halfHeight);
        foreach (var idx in jefColors)
            buf.WriteS32LE(idx);
        for (var i = 0; i < colorCount; i++)
            buf.WriteS32LE(0x0d);

        int xx = 0, yy = 0;
        for (var i = 0; i < stitchCount; i++)
        {
            var idx = i * StitchStride;
            var x = RoundInt(stitches[idx]);
            var y = RoundInt(stitches[idx + 1]);
            var cmd = (EmbroideryCommand)stitches[idx + 2];
            var dx = x - xx;
            var dy = y - yy;
            switch (cmd)
            {
                case EmbroideryCommand.Stitch:
                    WriteJefSplit(buf, dx, dy, []);
                    xx = x;
                    yy = y;
                    break;
                case EmbroideryCommand.Jump:
                    if (dx != 0 || dy != 0)
                        WriteJefSplit(buf, dx, dy, [0x80, 0x02]);
                    xx = x;
                    yy = y;
                    break;
                case EmbroideryCommand.ColorChange:
                case EmbroideryCommand.Stop:
                    // Moved there first: not every reader moves the needle by a colour change's own two bytes.
                    if (dx != 0 || dy != 0)
                        WriteJefSplit(buf, dx, dy, [0x80, 0x02]);
                    WriteJefSplit(buf, 0, 0, [0x80, 0x01]);
                    xx = x;
                    yy = y;
                    break;
                case EmbroideryCommand.SequinEject:
                    WriteJefSplit(buf, dx, dy, [0x80, 0x02]);
                    xx = x;
                    yy = y;
                    break;
                case EmbroideryCommand.Trim:
                case EmbroideryCommand.SequinMode:
                    break;
                case EmbroideryCommand.End:
                    buf.WriteBytes([0x80, 0x10]);
                    return buf.ToArray();
            }
        }
        buf.WriteBytes([0x80, 0x10]);
        return buf.ToArray();
    }
}
