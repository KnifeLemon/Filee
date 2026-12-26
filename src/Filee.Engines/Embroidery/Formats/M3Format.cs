// Reads and writes Juki AMS M3 embroidery files.

using static Filee.Engines.Embroidery.EmbroideryHelpers;

namespace Filee.Engines.Embroidery.Formats;

/// <summary>M3 uses a CSV-like header and sign-magnitude two-byte delta tokens scaled by 0.8.</summary>
internal static class M3Format
{
    private const string Header = ",,,,,,,10,0A\n";
    private const double Unit = 0.8;
    private const double RawPerUnit = 1.25;
    private const int MaxChunk = 62;
    private const int CmdStart = 0x7d;
    private const int CmdJump = 0x7e;
    private const int CmdTrim = 0xe0;
    private const int CmdStitch = 0xe1;
    private const int CmdColorChange = 0x2a;
    private const int CmdEnd = 0xfd;

    public static EmbroideryPattern Read(byte[] data)
    {
        var header = FindHeader(data);
        if (header < 0)
            throw new InvalidDataException("Invalid M3 header.");
        var stitches = new EmbroideryStitchBuffer(Math.Max(1024, (data.Length - header) / 2 + 8));
        var pos = header + Header.Length;
        int rawX = 0, rawY = 0;
        var mode = EmbroideryCommand.Stitch;
        var done = false;
        while (!done && pos + 1 < data.Length)
        {
            var b0 = data[pos];
            var b1 = data[pos + 1];
            pos += 2;
            if (b0 == 0x80)
            {
                switch (b1)
                {
                    case CmdEnd:
                        done = true;
                        break;
                    case CmdJump:
                        mode = EmbroideryCommand.Jump;
                        break;
                    case CmdStitch:
                        mode = EmbroideryCommand.Stitch;
                        break;
                    case CmdTrim:
                        stitches.Push(RoundInt(rawX * Unit), RoundInt(rawY * Unit), EmbroideryCommand.Trim);
                        break;
                    case CmdColorChange:
                        stitches.Push(RoundInt(rawX * Unit), RoundInt(rawY * Unit), EmbroideryCommand.ColorChange);
                        break;
                }
                continue;
            }
            rawX += SignMagnitude(b0);
            rawY += SignMagnitude(b1);
            stitches.Push(RoundInt(rawX * Unit), RoundInt(rawY * Unit), mode);
        }
        var x = RoundInt(rawX * Unit);
        var y = RoundInt(rawY * Unit);
        stitches.Push(x, y, EmbroideryCommand.End);
        return new EmbroideryPattern(stitches.ToArray(), stitches.Count);
    }

    // Header line is followed by 0x80 control tokens and even-magnitude deltas.
    public static byte[] Write(EmbroideryPattern pattern, string? variant = null)
    {
        var output = new EmbroideryByteWriter(1024 + pattern.StitchCount * 4);
        output.WriteString(Header);
        output.WriteBytes([0x80, CmdStart]);
        int rawX = 0, rawY = 0;
        for (var i = 0; i < pattern.StitchCount; i++)
        {
            var idx = i * StitchStride;
            var x = RoundInt(pattern.Stitches[idx]);
            var y = RoundInt(pattern.Stitches[idx + 1]);
            var command = (EmbroideryCommand)pattern.Stitches[idx + 2];
            var targetX = RoundInt(x * RawPerUnit);
            var targetY = RoundInt(y * RawPerUnit);
            switch (command)
            {
                case EmbroideryCommand.Stitch:
                case EmbroideryCommand.Jump:
                case EmbroideryCommand.SequinEject:
                    output.WriteBytes([0x80, (byte)(command == EmbroideryCommand.Jump ? CmdJump : CmdStitch)]);
                    (rawX, rawY) = WriteMove(output, rawX, rawY, targetX, targetY);
                    break;
                case EmbroideryCommand.Trim:
                    output.WriteBytes([0x80, CmdTrim]);
                    break;
                case EmbroideryCommand.Stop:
                case EmbroideryCommand.ColorChange:
                    output.WriteBytes([0x80, CmdColorChange]);
                    break;
                case EmbroideryCommand.End:
                    i = pattern.StitchCount;
                    break;
                case EmbroideryCommand.SequinMode:
                    break;
            }
        }
        output.WriteBytes([0x80, CmdEnd]);
        return output.ToArray();
    }

    // Bit 7 signs each delta byte; bits 0-6 hold magnitude.
    private static int SignMagnitude(byte value) => (value & 0x80) != 0 ? -(value & 0x7f) : value;

    private static int FindHeader(byte[] data)
    {
        var last = data.Length - Header.Length;
        for (var i = 0; i <= last; i++)
        {
            var match = true;
            for (var j = 0; j < Header.Length; j++)
            {
                if (data[i + j] != Header[j])
                {
                    match = false;
                    break;
                }
            }
            if (match)
                return i;
        }
        return -1;
    }

    private static int EvenRound(double value) => RoundInt(Round(value / 2) * 2);

    private static void WriteDelta(EmbroideryByteWriter output, int dx, int dy) =>
        output.WriteBytes([(byte)(dx < 0 ? 0x80 | -dx : (byte)dx), (byte)(dy < 0 ? 0x80 | -dy : (byte)dy)]);

    private static (int RawX, int RawY) WriteMove(
        EmbroideryByteWriter output,
        int fromRawX,
        int fromRawY,
        int toRawX,
        int toRawY)
    {
        var rawX = fromRawX;
        var rawY = fromRawY;

        // Moves split into 62-unit chunks so each byte stays even and in range.
        for (; ; )
        {
            var remX = toRawX - rawX;
            var remY = toRawY - rawY;
            if (Math.Abs(remX) <= MaxChunk && Math.Abs(remY) <= MaxChunk)
            {
                var stepX = EvenRound(remX);
                var stepY = EvenRound(remY);
                WriteDelta(output, stepX, stepY);
                return (rawX + stepX, rawY + stepY);
            }

            // Chunk progress is guaranteed on the dominant axis.
            var sx = Math.Clamp(EvenRound(remX / 2.0), -MaxChunk, MaxChunk);
            var sy = Math.Clamp(EvenRound(remY / 2.0), -MaxChunk, MaxChunk);
            if (sx == 0 && sy == 0)
            {
                if (Math.Abs(remX) >= Math.Abs(remY))
                    sx = Math.Sign(remX) * 2;
                else
                    sy = Math.Sign(remY) * 2;
            }
            WriteDelta(output, sx, sy);
            rawX += sx;
            rawY += sy;
        }
    }
}
