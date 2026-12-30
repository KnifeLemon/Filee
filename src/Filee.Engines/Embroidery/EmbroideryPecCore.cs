// Shared Brother PEC header, stitch block and stitch codec used by PEC, PHB and PHC.

using System.Text.RegularExpressions;
using static Filee.Engines.Embroidery.EmbroideryHelpers;

namespace Filee.Engines.Embroidery;

/// <summary>Encodes and decodes Brother PEC stitch streams and headers.</summary>
internal static class EmbroideryPecCore
{
    private const int IconStride = 6;
    private const int IconHeight = 38;
    private const int IconBytes = IconStride * IconHeight;
    private const int JumpCode = 0x10;
    private const int TrimCode = 0x20;
    private const int FlagLong = 0x80;
    private const int MaxPecDelta = 2047;
    private const int MaxPecColors = 256;

    private static readonly Regex NonAlphanumeric = new("[^A-Za-z0-9]", RegexOptions.Compiled);

    private static void WritePecValue(EmbroideryByteWriter buf, int value, bool longForm, int flag)
    {
        if (!longForm && value > -64 && value < 63)
        {
            buf.WriteU8(value & 0x7f);
            return;
        }
        var encoded = (value & 0x0fff) | 0x8000 | (flag << 8);
        buf.WriteU8((encoded >> 8) & 0xff);
        buf.WriteU8(encoded & 0xff);
    }

    private static void WritePecSplit(EmbroideryByteWriter buf, int dx, int dy, bool longForm, int flag)
    {
        var remX = dx;
        var remY = dy;
        while (Math.Abs(remX) > MaxPecDelta || Math.Abs(remY) > MaxPecDelta)
        {
            var stepX = Math.Clamp(remX, -MaxPecDelta, MaxPecDelta);
            var stepY = Math.Clamp(remY, -MaxPecDelta, MaxPecDelta);
            WritePecValue(buf, stepX, true, flag);
            WritePecValue(buf, stepY, true, flag);
            remX -= stepX;
            remY -= stepY;
        }
        WritePecValue(buf, remX, longForm, flag);
        WritePecValue(buf, remY, longForm, flag);
    }

    private static void WritePecJump(EmbroideryByteWriter buf, int dx, int dy) => WritePecSplit(buf, dx, dy, true, JumpCode);

    private static void WritePecTrimJump(EmbroideryByteWriter buf, int dx, int dy) => WritePecSplit(buf, dx, dy, true, TrimCode);

    // Stitches use short signed deltas; jumps and trims use long-form flags.
    private static void WritePecStitch(EmbroideryByteWriter buf, int dx, int dy) => WritePecSplit(buf, dx, dy, false, 0);

    // The PEC header stores up to 256 indices into Brother's colour chart.
    public static void WriteHeader(EmbroideryByteWriter buf, string name, List<EmbroideryThread> threads)
    {
        var safeName = NonAlphanumeric.Replace(name, "")[..Math.Min(8, NonAlphanumeric.Replace(name, "").Length)];
        buf.WriteString($"LA:{safeName.PadRight(16)}\r");
        buf.WritePadding(12, 0x20);
        buf.WriteU8(0xff);
        buf.WriteU8(0x00);
        buf.WriteU8(IconStride);
        buf.WriteU8(IconHeight);
        var count = Math.Min(threads.Count, MaxPecColors);
        buf.WritePadding(12, 0x20);
        if (count > 0)
        {
            buf.WriteU8(count - 1);
            for (var i = 0; i < count; i++)
                buf.WriteU8(EmbroideryWriterHelpers.NearestPaletteIndex(threads[i], EmbroideryPalettes.Pec, 1));
            for (var i = count; i < 463; i++)
                buf.WriteU8(0x20);
        }
        else
        {
            buf.WriteBytes([0x64, 0x20, 0x00, 0x20, 0x00, 0x20, 0x20, 0x20, 0xff]);
            buf.WritePadding(454, 0x20);
        }
    }

    // The stitch block starts with a U24LE length placeholder patched after encoding.
    public static void WriteBlock(EmbroideryByteWriter buf, EmbroideryPattern pattern)
    {
        var start = buf.Position;
        buf.WriteU8(0x00);
        buf.WriteU8(0x00);
        var lengthOffset = buf.Position;
        buf.WriteU24LE(0);
        buf.WriteBytes([0x31, 0xff, 0xf0]);
        var width = Math.Max(0, EmbroideryHelpers.RoundInt(pattern.Bounds.MaxX - pattern.Bounds.MinX));
        var height = Math.Max(0, EmbroideryHelpers.RoundInt(pattern.Bounds.MaxY - pattern.Bounds.MinY));
        buf.WriteU16LE(width);
        buf.WriteU16LE(height);
        buf.WriteU16LE(0x01e0);
        buf.WriteU16LE(0x01b0);
        WritePecJump(buf, -EmbroideryHelpers.RoundInt(pattern.Bounds.MinX), -EmbroideryHelpers.RoundInt(pattern.Bounds.MinY));
        WriteStitches(buf, pattern);
        buf.PatchU24LE(lengthOffset, buf.Position - start);
    }

    // PEC switches between stitch and jump modes via zero-delta records.
    public static void WriteStitches(EmbroideryByteWriter buf, EmbroideryPattern pattern)
    {
        int xx = 0, yy = 0;
        var colorTwo = true;
        var jumping = true;
        var trimmed = false;
        for (var i = 0; i < pattern.StitchCount; i++)
        {
            var idx = i * StitchStride;
            var x = EmbroideryHelpers.RoundInt(pattern.Stitches[idx]);
            var y = EmbroideryHelpers.RoundInt(pattern.Stitches[idx + 1]);
            var command = (EmbroideryCommand)pattern.Stitches[idx + 2];
            var dx = x - xx;
            var dy = y - yy;
            switch (command)
            {
                case EmbroideryCommand.Stitch:
                    if (jumping)
                    {
                        if (dx != 0 || dy != 0)
                        {
                            if (trimmed)
                                WritePecTrimJump(buf, dx, dy);
                            else
                                WritePecJump(buf, dx, dy);
                        }
                        WritePecStitch(buf, 0, 0);
                        jumping = false;
                        trimmed = false;
                        xx = x;
                        yy = y;
                        break;
                    }
                    trimmed = false;
                    WritePecStitch(buf, dx, dy);
                    xx = x;
                    yy = y;
                    break;

                // Trim jumps use the 0x20 flag; ordinary jumps use 0x10.
                case EmbroideryCommand.Jump:
                    jumping = true;
                    if (trimmed)
                        WritePecTrimJump(buf, dx, dy);
                    else
                        WritePecJump(buf, dx, dy);
                    xx = x;
                    yy = y;
                    break;
                case EmbroideryCommand.Trim:
                    trimmed = true;
                    break;
                case EmbroideryCommand.ColorChange:
                case EmbroideryCommand.Stop:
                    if (dx != 0 || dy != 0)
                    {
                        jumping = true;
                        if (trimmed)
                            WritePecTrimJump(buf, dx, dy);
                        else
                            WritePecJump(buf, dx, dy);
                        xx = x;
                        yy = y;
                    }

                    // Colour changes carry a 0xFE 0xB0 marker and alternate colour slot.
                    buf.WriteBytes([0xfe, 0xb0, (byte)(colorTwo ? 0x02 : 0x01)]);
                    colorTwo = !colorTwo;
                    break;
                case EmbroideryCommand.End:
                    buf.WriteU8(0xff);
                    return;
                case EmbroideryCommand.SequinEject:
                    jumping = true;
                    WritePecJump(buf, dx, dy);
                    xx = x;
                    yy = y;
                    break;
                case EmbroideryCommand.SequinMode:
                    break;
            }
        }
    }

    // One master thumbnail plus one blank thumbnail per thread occupy 228 bytes each.
    public static void WriteGraphics(EmbroideryByteWriter buf, int threadCount) => buf.WritePadding((1 + threadCount) * IconBytes, 0x00);

    // Escape 0xFE 0xB0 marks a colour change; 0xFF ends the stream.
    public static void ParseStitches(byte[] data, int offset, EmbroideryStitchBuffer stitches, double startX = 0,
        double startY = 0, bool requireEnd = false)
    {
        double x = startX, y = startY;
        var ended = false;
        while (offset + 1 < data.Length)
        {
            var val1 = data[offset];
            var val2 = data[offset + 1];
            offset += 2;
            if (val1 == 0xff && (val2 == 0xf0 || val2 == 0x00))
            {
                ended = true;
                break;
            }
            if (val1 == 0xfe && val2 == 0xb0)
            {
                offset += 1;
                stitches.Push(x, y, EmbroideryCommand.ColorChange);
                continue;
            }
            var jump = false;

            // Long form sets 0x80 and packs a 12-bit signed delta with jump or trim flags.
            var trim = false;
            int dx, dy;
            var currentVal2 = val2;
            if ((val1 & FlagLong) != 0)
            {
                if ((val1 & TrimCode) != 0)
                    trim = true;
                if ((val1 & JumpCode) != 0)
                    jump = true;
                dx = EmbroideryHelpers.Signed12((val1 << 8) | currentVal2);
                if (offset >= data.Length)
                    break;
                currentVal2 = data[offset++];
            }
            else
            {
                dx = EmbroideryHelpers.Signed7(val1);
            }
            if ((currentVal2 & FlagLong) != 0)
            {
                if ((currentVal2 & TrimCode) != 0)
                    trim = true;
                if ((currentVal2 & JumpCode) != 0)
                    jump = true;
                if (offset >= data.Length)
                    break;
                var val3 = data[offset++];
                dy = EmbroideryHelpers.Signed12((currentVal2 << 8) | val3);
            }
            else
            {
                dy = EmbroideryHelpers.Signed7(currentVal2);
            }

            // Long-form values carry 12-bit signed deltas and jump or trim flags.
            x += dx;
            y += dy;
            if (trim)
            {
                stitches.Push(x - dx, y - dy, EmbroideryCommand.Trim);
                stitches.Push(x, y, EmbroideryCommand.Jump);
            }
            else if (jump)
            {
                stitches.Push(x, y, EmbroideryCommand.Jump);
            }
            else
            {
                stitches.Push(x, y, EmbroideryCommand.Stitch);
            }
        }
        if (!ended && offset < data.Length && data[offset] == 0xff)
            ended = true;
        if (requireEnd && !ended)
            throw new InvalidDataException("PEC: end record is missing.");
        stitches.Push(x, y, EmbroideryCommand.End);
    }

    // Adjacent identical thread colours become a Stop instead of a ColorChange.
    public static void InterpolateDuplicateColorAsStop(EmbroideryStitchBuffer stitches, List<EmbroideryThread> threads)
    {
        var threadIndex = 0;
        var initColor = true;

        // Adjacent identical thread colours become a Stop instead of a ColorChange.
        int? lastChange = null;
        for (var i = 0; i < stitches.Count; i++)
        {
            var command = (EmbroideryCommand)stitches.Data[i * StitchStride + 2];
            if (command == EmbroideryCommand.Stitch)
            {
                if (!initColor)
                    continue;
                if (threadIndex >= threads.Count)
                    return;
                if (lastChange is { } change && threadIndex > 0 && threadIndex < threads.Count &&
                    threads[threadIndex - 1].Color == threads[threadIndex].Color)
                {
                    threads.RemoveAt(threadIndex);
                    stitches.Data[change * StitchStride + 2] = (int)EmbroideryCommand.Stop;
                }
                else
                {
                    threadIndex++;
                }
                initColor = false;
            }
            else if (command == EmbroideryCommand.ColorChange)
            {
                initColor = true;
                lastChange = i;
            }
        }
    }
}
