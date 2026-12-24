// Reads and writes Proel ProFlex PUM embroidery files.

using static Filee.Engines.Embroidery.EmbroideryHelpers;

namespace Filee.Engines.Embroidery.Formats;

/// <summary>PUM stores sign flags inside a command byte after a 512-byte header.</summary>
internal static class PumFormat
{
    private const int HeaderSize = 0x200;
    private const int RecordSize = 3;
    private const int MaxDelta = 0xff;
    private const int CmdJump = 0x20;
    private const int CmdBoundary = 0x80;
    private const int SignDx = 0x02;
    private const int SignDy = 0x01;
    private const int SpecialColorChange = 1;
    private const int SpecialStart = 5;
    private const int SpecialEnd = 6;
    private const int SpecialTrim = 12;

    public static EmbroideryPattern Read(byte[] data)
    {
        if (data.Length < HeaderSize)
            throw new InvalidDataException("PUM file too short.");
        if (data[0] != '0' || data[1] != '0' || data[2] != '0' || data[3] != '0')
            throw new InvalidDataException("Invalid PUM header.");
        var recordCount = (int)ReadU32LE(data, 4);
        if (recordCount <= 0 || (long)HeaderSize + (long)recordCount * RecordSize > data.Length)
            throw new InvalidDataException("Corrupt PUM record table.");
        var stitches = new EmbroideryStitchBuffer(Math.Max(1024, recordCount + 8));
        int x = 0, y = 0, colorChanges = 0;
        var ended = false;
        for (var i = 0; i < recordCount; i++)
        {
            var offset = HeaderSize + i * RecordSize;
            var dxAbs = ReadU8(data, offset);
            var dyAbs = ReadU8(data, offset + 1);
            var cmd = ReadU8(data, offset + 2);
            if ((cmd & CmdBoundary) != 0)
            {
                if (dxAbs == SpecialColorChange)
                {
                    stitches.Push(x, y, EmbroideryCommand.ColorChange);
                    colorChanges++;
                }
                else if (dxAbs == SpecialTrim)
                {
                    stitches.Push(x, y, EmbroideryCommand.Trim);
                }
                else if (dxAbs == SpecialEnd)
                {
                    PushEnd(stitches, x, y);
                    ended = true;
                }
                continue;
            }
            x += (cmd & SignDx) != 0 ? -dxAbs : dxAbs;
            y += (cmd & SignDy) != 0 ? -dyAbs : dyAbs;
            stitches.Push(x, y, (cmd & CmdJump) != 0 ? EmbroideryCommand.Jump : EmbroideryCommand.Stitch);
        }
        if (!ended)
            PushEnd(stitches, x, y);
        var threads = Enumerable.Range(0, colorChanges + 1)
            .Select(i => new EmbroideryThread(DefaultThreadColors[i % DefaultThreadColors.Length], $"Color {i + 1}"))
            .ToList();
        return new EmbroideryPattern(stitches.ToArray(), stitches.Count, threads);
    }

    // 512-byte header stores a record count before 3-byte delta records.
    public static byte[] Write(EmbroideryPattern pattern, string? variant = null)
    {
        var records = new EmbroideryByteWriter(Math.Max(64, pattern.StitchCount * RecordSize));
        var recordCount = 0;
        var colorChanges = 0;
        int px = 0, py = 0;
        var ended = false;
        void PushRecord(int dx, int dy, int cmd)
        {
            records.WriteU8(Math.Abs(dx));
            records.WriteU8(Math.Abs(dy));
            records.WriteU8(cmd | (dx < 0 ? SignDx : 0) | (dy < 0 ? SignDy : 0));
            recordCount++;
        }
        void PushSpecial(int subtype)
        {
            records.WriteU8(subtype);
            records.WriteU8(0);
            records.WriteU8(CmdBoundary);
            recordCount++;
        }
        void PushMove(int dx, int dy, int cmd)
        {
            while (Math.Abs(dx) > MaxDelta || Math.Abs(dy) > MaxDelta)
            {
                var sx = Math.Clamp(dx, -MaxDelta, MaxDelta);
                var sy = Math.Clamp(dy, -MaxDelta, MaxDelta);
                PushRecord(sx, sy, cmd);
                dx -= sx;
                dy -= sy;
            }
            PushRecord(dx, dy, cmd);
        }
        PushSpecial(SpecialStart);

        // Special 0x80 boundary records carry start, trim, colour change and end.
        for (var i = 0; i < pattern.StitchCount; i++)
        {
            var idx = i * StitchStride;
            var x = RoundInt(pattern.Stitches[idx]);
            var y = RoundInt(pattern.Stitches[idx + 1]);
            var command = (EmbroideryCommand)pattern.Stitches[idx + 2];
            if (command is EmbroideryCommand.Stitch or EmbroideryCommand.Jump or EmbroideryCommand.SequinEject)
            {
                PushMove(x - px, y - py, command == EmbroideryCommand.Stitch ? 0x00 : CmdJump);
                px = x;
                py = y;
            }
            else if (command is EmbroideryCommand.ColorChange or EmbroideryCommand.Stop)
            {
                PushSpecial(SpecialColorChange);
                colorChanges++;
            }
            else if (command == EmbroideryCommand.Trim)
            {
                PushSpecial(SpecialTrim);
            }
            else if (command == EmbroideryCommand.End)
            {
                PushMove(x - px, y - py, 0x00);
                px = x;
                py = y;
                ended = true;
                break;
            }
        }
        if (!ended)
            PushMove(0, 0, 0x00);
        PushSpecial(SpecialEnd);

        var bounds = pattern.Bounds;
        var header = new EmbroideryByteWriter(HeaderSize);
        header.WriteString("0000");
        header.WriteU32LE(recordCount);
        header.WriteU16LE(RoundInt(bounds.MinX));
        header.WriteU16LE(RoundInt(bounds.MinY));
        header.WriteU16LE(RoundInt(bounds.MaxX));
        header.WriteU16LE(RoundInt(bounds.MaxY));
        header.WriteU16LE(px);
        header.WriteU16LE(py);
        header.WriteU16LE(127);
        header.WritePadding(0x78 - 0x16);
        header.WritePadding(0xdf - 0x78 + 1, 0x20);
        header.WriteU32LE(0);
        header.WriteU32LE(colorChanges);
        header.WriteString("NNNNN");
        header.WritePadding(0x14c - 0xed);
        header.WriteString("5N1");
        header.WritePadding(0x177 - 0x14f);
        header.WritePadding(0x1ff - 0x177 + 1, 0x20);
        header.WriteBytes(records.ToArray());
        return header.ToArray();
    }

    // The final move before the end marker is a position, never a stitch.
    private static void PushEnd(EmbroideryStitchBuffer stitches, double x, double y)
    {
        if (stitches.Count > 0)
        {
            var idx = (stitches.Count - 1) * StitchStride + 2;
            var previous = (EmbroideryCommand)stitches.Data[idx];
            if (previous is EmbroideryCommand.Stitch or EmbroideryCommand.Jump)
            {
                stitches.Data[idx] = (int)EmbroideryCommand.End;
                return;
            }
        }
        stitches.Push(x, y, EmbroideryCommand.End);
    }
}
