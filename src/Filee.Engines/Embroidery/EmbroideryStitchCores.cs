// Shared DST, DSZ and EXP stitch encoders and decoders used by related formats.

using static Filee.Engines.Embroidery.EmbroideryHelpers;

namespace Filee.Engines.Embroidery;

/// <summary>Tajima DST record codec shared by DST-derived formats.</summary>
internal static class DstStitches
{
    private const int MaxDelta = 121;
    private const int TrimJumpThreshold = 3;

    private static readonly sbyte[] DxB0 = BuildTable([(0x04, 9), (0x08, -9), (0x01, 1), (0x02, -1)]);
    private static readonly sbyte[] DxB1 = BuildTable([(0x04, 27), (0x08, -27), (0x01, 3), (0x02, -3)]);
    private static readonly sbyte[] DxB2 = BuildTable([(0x04, 81), (0x08, -81)]);
    private static readonly sbyte[] DyB0 = BuildTable([(0x20, 9), (0x10, -9), (0x80, 1), (0x40, -1)]);
    private static readonly sbyte[] DyB1 = BuildTable([(0x20, 27), (0x10, -27), (0x80, 3), (0x40, -3)]);
    private static readonly sbyte[] DyB2 = BuildTable([(0x20, 81), (0x10, -81)]);

    // Lookup tables replace ten bit tests with three byte lookups per record.
    private static sbyte[] BuildTable((int Bit, int Delta)[] pairs)
    {
        var table = new sbyte[256];
        for (var b = 0; b < 256; b++)
        {
            var value = 0;
            foreach (var (bit, delta) in pairs)
                if ((b & bit) != 0)
                    value += delta;
            table[b] = (sbyte)value;
        }
        return table;
    }

    private static (int B0, int B1, int B2) EncodeRecord(int x, int y, bool isJump)
    {
        int b0 = 0, b1 = 0, b2 = 0x03;
        if (isJump)
            b2 |= 0x80;
        y = -y;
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

        // Y axis sums the upper nibble and top bit pair, negated on read.
        if (y < -4) { b0 |= 0x10; y += 9; }
        if (y > 1) { b1 |= 0x80; y -= 3; }
        if (y < -1) { b1 |= 0x40; y += 3; }
        if (y > 0) { b0 |= 0x80; y -= 1; }
        if (y < 0) { b0 |= 0x40; y += 1; }
        return (b0, b1, b2);
    }

    // Deltas above 121 split into intermediate jumps before the final record.
    private static void WriteDelta(EmbroideryByteWriter buf, int dx, int dy, bool isJump) =>
        EmbroideryWriterHelpers.ForEachSplitDelta(dx, dy, MaxDelta, isJump, (sx, sy, jump) =>
        {
            var (b0, b1, b2) = EncodeRecord(EmbroideryHelpers.RoundInt(sx), EmbroideryHelpers.RoundInt(sy), jump);
            buf.WriteBytes([(byte)b0, (byte)b1, (byte)b2]);
        });

    public static void WriteStitches(EmbroideryByteWriter buf, float[] stitches, int stitchCount)
    {
        int xx = 0, yy = 0;
        var sequinMode = false;

        void SetSequinMode(bool on)
        {
            if (sequinMode == on)
                return;
            sequinMode = on;
            buf.WriteBytes([0x00, 0x00, 0x43]);
        }

        for (var i = 0; i < stitchCount; i++)
        {
            var idx = i * StitchStride;
            var x = EmbroideryHelpers.RoundInt(stitches[idx]);
            var y = EmbroideryHelpers.RoundInt(stitches[idx + 1]);
            var command = (EmbroideryCommand)stitches[idx + 2];
            var dx = x - xx;
            var dy = y - yy;

            switch (command)
            {
                case EmbroideryCommand.Stitch:
                    xx = x;
                    yy = y;
                    WriteDelta(buf, dx, dy, false);
                    break;
                case EmbroideryCommand.Jump:
                    if (dx != 0 || dy != 0)
                    {
                        SetSequinMode(false);
                        xx = x;
                        yy = y;
                        WriteDelta(buf, dx, dy, true);
                    }
                    break;

                // Trim emits a zigzag jump pair; colour change emits 0x00 0x00 0xC3.
                case EmbroideryCommand.Trim:
                    SetSequinMode(false);
                    var (a0, a1, a2) = EncodeRecord(2, 2, true);
                    var (b0, b1, b2) = EncodeRecord(-4, -4, true);
                    var (c0, c1, c2) = EncodeRecord(2, 2, true);
                    buf.WriteBytes([(byte)a0, (byte)a1, (byte)a2, (byte)b0, (byte)b1, (byte)b2, (byte)c0, (byte)c1, (byte)c2]);
                    break;
                case EmbroideryCommand.ColorChange:
                case EmbroideryCommand.Stop:
                    if (dx != 0 || dy != 0)
                    {
                        SetSequinMode(false);
                        xx = x;
                        yy = y;
                        WriteDelta(buf, dx, dy, true);
                    }
                    buf.WriteBytes([0x00, 0x00, 0xc3]);
                    break;
                case EmbroideryCommand.SequinMode:
                    sequinMode = !sequinMode;
                    buf.WriteBytes([0x00, 0x00, 0x43]);
                    break;
                case EmbroideryCommand.SequinEject:
                    SetSequinMode(true);
                    xx = x;
                    yy = y;
                    WriteDelta(buf, dx, dy, true);
                    break;
                case EmbroideryCommand.End:
                    buf.WriteBytes([0x00, 0x00, 0xf3]);
                    return;
            }
        }
        buf.WriteBytes([0x00, 0x00, 0xf3]);
    }

    // DST flags in b2 distinguish end, colour change, sequin mode, jump and stitch.
    public static void ParseStitches(byte[] data, EmbroideryStitchBuffer stitches, int startOffset = 512,
        bool requireEnd = false)
    {
        var offset = startOffset;
        int x = 0, y = 0;
        var sequinMode = false;
        var ended = false;
        while (offset + 2 < data.Length)
        {
            var b0 = data[offset];
            var b1 = data[offset + 1];
            var b2 = data[offset + 2];
            offset += 3;
            if ((b2 & 0x03) != 0x03)
                throw new InvalidDataException("DST: invalid record flags.");
            var dx = DxB0[b0] + DxB1[b1] + DxB2[b2];
            var dy = -(DyB0[b0] + DyB1[b1] + DyB2[b2]);
            x += dx;
            y += dy;
            if ((b2 & 0xf3) == 0xf3)
            {
                if (requireEnd && (b0 != 0 || b1 != 0))
                    throw new InvalidDataException("DST: invalid end record.");
                ended = true;
                break;
            }
            if ((b2 & 0xc3) == 0xc3)
            {
                stitches.Push(x, y, EmbroideryCommand.ColorChange);
                continue;
            }
            if ((b2 & 0x43) == 0x43)
            {
                sequinMode = !sequinMode;
                stitches.Push(x, y, EmbroideryCommand.SequinMode);
                continue;
            }
            if ((b2 & 0x83) == 0x83)
            {
                stitches.Push(x, y, sequinMode ? EmbroideryCommand.SequinEject : EmbroideryCommand.Jump);
                continue;
            }
            stitches.Push(x, y, EmbroideryCommand.Stitch);
        }
        if (requireEnd && !ended)
            throw new InvalidDataException("DST: end record is missing.");
        stitches.Push(x, y, EmbroideryCommand.End);

        var coalesced = EmbroideryStitchTools.CoalesceSplitLongStitches(stitches.Data, stitches.Count, MaxDelta);
        var processed = EmbroideryStitchTools.InterpolateTrims(coalesced.Data, coalesced.Count, TrimJumpThreshold, null, true);
        stitches.Data = processed.Data;
        stitches.Count = processed.Count;
    }
}

/// <summary>ZSK DSZ record codec shared by DSZ, FXY and GT formats.</summary>
internal static class DszStitches
{
    private const int MaxDelta = 255;

    private static (int Ctrl, int Dx, int Dy) BuildCtrl(int dx, int dy, int cmd)
    {
        var ctrl = cmd;
        if (dx < 0)
            ctrl |= 0x40;
        if (dy >= 0)
            ctrl |= 0x20;
        return (ctrl, dx, dy);
    }

    private static void WriteRecord(EmbroideryByteWriter buf, int dx, int dy, int cmd)
    {
        var (ctrl, ddx, ddy) = BuildCtrl(dx, dy, cmd);
        buf.WriteU8(Math.Abs(ddy));
        buf.WriteU8(Math.Abs(ddx));
        buf.WriteU8(ctrl);
    }

    private static void WriteSplit(EmbroideryByteWriter buf, int dx, int dy, int finalCmd)
    {
        while (Math.Abs(dx) > MaxDelta || Math.Abs(dy) > MaxDelta)
        {
            var px = Math.Clamp(dx, -MaxDelta, MaxDelta);
            var py = Math.Clamp(dy, -MaxDelta, MaxDelta);
            WriteRecord(buf, px, py, 0x01);
            dx -= px;
            dy -= py;
        }
        WriteRecord(buf, dx, dy, finalCmd);
    }

    // DSZ records carry absolute magnitudes plus sign bits in the control byte.
    public static void WriteStitches(EmbroideryByteWriter buf, float[] stitches, int stitchCount)
    {
        int xx = 0, yy = 0, needle = 0;
        for (var i = 0; i < stitchCount; i++)
        {
            var idx = i * StitchStride;
            var x = EmbroideryHelpers.RoundInt(stitches[idx]);
            var y = EmbroideryHelpers.RoundInt(stitches[idx + 1]);
            var command = (EmbroideryCommand)stitches[idx + 2];
            var dx = x - xx;
            var dy = y - yy;
            switch (command)
            {
                case EmbroideryCommand.Stitch:
                    WriteSplit(buf, dx, dy, 0x00);
                    xx = x;
                    yy = y;
                    break;
                case EmbroideryCommand.Jump:
                    if (dx != 0 || dy != 0)
                        WriteSplit(buf, dx, dy, 0x01);
                    xx = x;
                    yy = y;
                    break;
                case EmbroideryCommand.Trim:
                    buf.WriteBytes([0x00, 0x00, 0x9b]);
                    break;
                case EmbroideryCommand.Stop:
                    if (dx != 0 || dy != 0)
                    {
                        WriteSplit(buf, dx, dy, 0x01);
                        xx = x;
                        yy = y;
                    }
                    buf.WriteBytes([0x00, 0x00, 0x82]);
                    break;

                // ZSK needle controls 0x83-0x9A cycle through 24 needles.
                case EmbroideryCommand.ColorChange:
                    if (dx != 0 || dy != 0)
                    {
                        WriteSplit(buf, dx, dy, 0x01);
                        xx = x;
                        yy = y;
                    }
                    needle++;
                    buf.WriteBytes([0x00, 0x00, (byte)(0x82 + ((needle - 1) % 24 + 1))]);
                    break;
                case EmbroideryCommand.SequinEject:
                    WriteSplit(buf, dx, dy, 0x01);
                    xx = x;
                    yy = y;
                    break;
                case EmbroideryCommand.SequinMode:
                    break;

                // The 0x90 0x1A terminator ends DSZ stitch data.
                case EmbroideryCommand.End:
                    buf.WriteBytes([0x00, 0x00, 0x90, 0x1a]);
                    return;
            }
        }
        buf.WriteBytes([0x00, 0x00, 0x90, 0x1a]);
    }

    public static void ParseStitches(byte[] data, EmbroideryStitchBuffer stitches, int startOffset,
        bool requireEnd = false)
    {
        var pos = startOffset;
        int x = 0, y = 0;
        var hasStitched = false;
        var pendingColorChange = false;
        var ended = false;
        while (pos + 2 < data.Length)
        {
            var dy = -data[pos];
            int dx = data[pos + 1];
            var ctrl = data[pos + 2];
            pos += 3;
            if ((ctrl & 0x40) != 0)
                dx = -dx;
            if ((ctrl & 0x20) != 0)
                dy = -dy;
            var cmd = ctrl & 0x1f;

            // A trailing [0, 0, 0] sentinel ends the DSZ stream without a stitch.
            if (cmd == 0)
            {
                if (ctrl == 0 && dx == 0 && dy == 0 && pos >= data.Length)
                {
                    ended = true;
                    break;
                }
                if (pendingColorChange)
                {
                    stitches.Push(x, y, EmbroideryCommand.ColorChange);
                    pendingColorChange = false;
                }
                x += dx;
                y += dy;
                stitches.Push(x, y, EmbroideryCommand.Stitch);
                hasStitched = true;
                continue;
            }
            if (cmd == 1)
            {
                x += dx;
                y += dy;
                stitches.Push(x, y, EmbroideryCommand.Jump);
                continue;
            }
            if (ctrl == 0x82)
            {
                stitches.Push(x, y, EmbroideryCommand.Stop);
                continue;
            }
            if (ctrl == 0x9b)
            {
                stitches.Push(x, y, EmbroideryCommand.Trim);
                continue;
            }

            // The 0x90 0x1A terminator ends the DSZ stitch stream; 0x90 alone is needle 14.
            if (ctrl == 0x90 && dx == 0 && dy == 0 && pos < data.Length && data[pos] == 0x1a)
            {
                ended = true;
                break;
            }

            // Needle changes 0x83-0x9A are tracked separately from stitches.
            if (ctrl is >= 0x83 and <= 0x9a)
            {
                if (hasStitched)
                    pendingColorChange = true;
                continue;
            }
            throw new InvalidDataException("DSZ: unknown control record.");
        }
        if (requireEnd && !ended)
            throw new InvalidDataException("DSZ: end record is missing.");
        stitches.Push(x, y, EmbroideryCommand.End);
    }
}

/// <summary>Melco EXP record codec shared by EXP and STX formats.</summary>
internal static class ExpStitches
{
    private const int MaxDelta = 127;

    // EXP prefixes large or jump displacements with a 0x80 0x04 control pair.
    private static void WriteExpDelta(EmbroideryByteWriter buf, int dx, int dy, bool isJump) =>
        EmbroideryWriterHelpers.ForEachSplitDelta(dx, dy, MaxDelta, isJump, (sx, sy, jump) =>
        {
            if (jump)
                buf.WriteBytes([0x80, 0x04]);
            buf.WriteS8(EmbroideryHelpers.RoundInt(sx));
            buf.WriteS8(-EmbroideryHelpers.RoundInt(sy));
        });

    public static void WriteStitches(EmbroideryByteWriter buf, float[] stitches, int stitchCount)
    {
        int xx = 0, yy = 0;
        for (var i = 0; i < stitchCount; i++)
        {
            var idx = i * StitchStride;
            var x = EmbroideryHelpers.RoundInt(stitches[idx]);
            var y = EmbroideryHelpers.RoundInt(stitches[idx + 1]);
            var command = (EmbroideryCommand)stitches[idx + 2];
            var dx = x - xx;
            var dy = y - yy;
            switch (command)
            {

                // Normal EXP stitches are two signed bytes; jumps carry control prefixes.
                case EmbroideryCommand.Stitch:
                    xx = x;
                    yy = y;
                    WriteExpDelta(buf, dx, dy, false);
                    break;
                case EmbroideryCommand.Jump:
                    xx = x;
                    yy = y;
                    if (dx != 0 || dy != 0)
                        WriteExpDelta(buf, dx, dy, true);
                    break;
                case EmbroideryCommand.Trim:
                    buf.WriteBytes([0x80, 0x80, 0x07, 0x00]);
                    break;
                case EmbroideryCommand.ColorChange:
                case EmbroideryCommand.Stop:
                    buf.WriteBytes([0x80, 0x01, 0x00, 0x00]);
                    break;
                case EmbroideryCommand.SequinEject:
                    xx = x;
                    yy = y;
                    WriteExpDelta(buf, dx, dy, true);
                    break;
                case EmbroideryCommand.SequinMode:
                    break;
                case EmbroideryCommand.End:
                    return;
            }
        }
    }

    // Control byte 0x80 introduces jump, trim and colour-change records.
    public static void ParseStitches(byte[] data, EmbroideryStitchBuffer stitches, int startOffset = 0)
    {
        int x = 0, y = 0, offset = startOffset;
        while (offset + 1 < data.Length)
        {
            var b0 = data[offset];
            var b1 = data[offset + 1];
            offset += 2;
            if (b0 != 0x80)
            {
                x += b0 < 0x80 ? b0 : b0 - 0x100;
                y -= b1 < 0x80 ? b1 : b1 - 0x100;
                stitches.Push(x, y, EmbroideryCommand.Stitch);
                continue;
            }
            var ctrl = b1;
            if (ctrl is not (0x01 or 0x02 or 0x04 or 0x80))
                throw new InvalidDataException("EXP: unknown control record.");
            if (offset + 1 >= data.Length)
                throw new InvalidDataException("EXP: truncated control record.");
            var rawX = data[offset];
            var rawY = data[offset + 1];
            var dx = rawX < 0x80 ? rawX : rawX - 0x100;
            var dy = rawY < 0x80 ? -rawY : 0x100 - rawY;
            offset += 2;
            if (ctrl == 0x80)
            {
                stitches.Push(x, y, EmbroideryCommand.Trim);
                continue;
            }
            if (ctrl == 0x02)
            {
                x += dx;
                y += dy;
                stitches.Push(x, y, EmbroideryCommand.Stitch);
                continue;
            }
            if (ctrl == 0x04)
            {
                x += dx;
                y += dy;
                stitches.Push(x, y, EmbroideryCommand.Jump);
                continue;
            }

            // Colour change applies any encoded displacement before the command.
            if (ctrl == 0x01)
            {
                stitches.Push(x, y, EmbroideryCommand.ColorChange);
                if (dx != 0 || dy != 0)
                {
                    x += dx;
                    y += dy;
                    stitches.Push(x, y, EmbroideryCommand.Jump);
                }
                continue;
            }
            break;
        }
        stitches.Push(x, y, EmbroideryCommand.End);
    }
}
