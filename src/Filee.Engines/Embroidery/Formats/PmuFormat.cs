// Reads and writes Proel ProWin PMU embroidery files.

using System.Globalization;
using static Filee.Engines.Embroidery.EmbroideryHelpers;

namespace Filee.Engines.Embroidery.Formats;

/// <summary>PMU stores a fixed header, a blank preview and five-byte 1/100 mm delta records.</summary>
internal static class PmuFormat
{
    private const int CountOffset = 0xa0;
    private const int DataOffsetField = 0x18;
    private const int FirstColorOffset = 0xbe;
    private const int RecordSize = 5;
    private const int UnitsPerTenthMm = 10;
    private const int HeaderSize = 0x86c;
    private const int PreviewSize = 8640;
    private const int DataOffset = HeaderSize + PreviewSize;
    private const int MaxDelta = 0x7fff;
    private const int CmdJump = 0x20;
    private const int CmdSpecial = 0x80;
    private const int SpecialColorChange = 1;
    private const int SpecialTrim = 12;
    private const int SpecialEnd = 6;

    private const string PaletteHex =
        "0000002020203f3f3f4f4f4f5f5f5f7070707f7f7f8f8f8fa09f9fb0b0b0bfbfbfcfcfcfdfdfdfefefeff0f0f0ffffff" +
        "00007f0000900000a00000b00000cf0000e00000ff3f3fff5f6fff8080ff9f9fffafafffbfbfffc0c0ffc0d0ffe0e0ff" +
        "004080004f9f005faf006fcf006fdf0070ef007fff1080ff50afff70b0ff8fc0ffa0cfffb0d0ffcfdfffdfefffefffff" +
        "0f305f0f3f700f4f8f0f50a00f5fb00f6fc01070d00f7fe03090ef509fef6fafef7fb0f0a0cff0bfdff0cfdff0dfefff" +
        "0f5f700f6f800f70900f7f9f0f80a00f8fb00f90bf0f9fc00fafd00fb0df0fbfef0fc0f05fdfff80e0ffbfefffdff0ff" +
        "005f5f006f6f007f7f00909000a0a000b0b000c0c000d0d000e0e000efef00ffff2fffff6fffff8fffffafffffcfffff" +
        "005f40006f5000705f008f6f009f7000af8000bf9000cf9f00dfaf00efb000f0bf1fffcf4fffd070ffdf9fffefbfffef" +
        "002f00004000005f00007f00008000009f0000af0000c00000d00000ef0000ff005fff5f90ff90bfffbfd0ffd0e0ffe0" +
        "5f5f006f6f007f7f009090009f9f00afaf00bfbf00c0c000d0d000e0e000efef00f0f000ffff00ffff90ffffc0ffffe0" +
        "6f4f00805f009f7000af8000cf9000dfa000f0b000ffc01fffd05fffd06fffe090ffe0a0ffefb0ffefc0ffefcffff0e0" +
        "5f300f7f400f8f5010af6010bf6f1fd07f1fe0802fe09f4fefaf60efb07fefc090efcfa0f0dfbff0e0cfffefdffff0ef" +
        "5000007f00009f0000af0000cf0000ff0000ff4040ff5f5fff7070ff8080ff9f9fffafafffc0c0ffd0d0ffe0e0ffefef" +
        "70304f8f4060a04f6faf507fbf5f8fc06f9fc07fa0cf8fb0d09fbfdfafcfe0bfd0efcfdfefd0e0f0dfeff0efefffeff0" +
        "5f005f7f007f8f008f9f009fb000b0c000c0df00dfff00ffff3fffff5fffff70ffff90ffffafffffc0ffffd0ffffefff" +
        "6000906f00a07000b08000c08f00d09000e0a000f0af0fffbf30ffc050ffdf70ffe090ffefafffefc0fff0d0fff0e0ff" +
        "4000804f00905000a05000b05f00c06000cf6f00df6f00e07000ef8010ff9f40ffb06fffbf7fffc090ffe0cffff0efff";

    public static EmbroideryPattern Read(byte[] data)
    {
        if (data.Length < 0xa4)
            throw new InvalidDataException("PMU file too short.");
        if (ReadU32LE(data, 0) != 1)
            throw new InvalidDataException("Invalid PMU header.");
        var dataOffset = CheckedOffset(ReadU32LE(data, DataOffsetField), data.Length);
        var recordCount = CheckedCount(ReadU32LE(data, CountOffset), Math.Max(0, (data.Length - dataOffset) / RecordSize));
        if (recordCount <= 0 || dataOffset < 0x20)
            throw new InvalidDataException("Corrupt PMU record table.");
        var stitches = new EmbroideryStitchBuffer(Math.Max(1024, recordCount + 8));
        var colorIds = new List<int>();
        if (data.Length > FirstColorOffset)
            colorIds.Add(ReadU8(data, FirstColorOffset));
        double x = 0, y = 0;
        var ended = false;
        for (var i = 0; i < recordCount; i++)
        {
            var offset = dataOffset + i * RecordSize;
            var cmd = ReadU8(data, offset + 4);
            if ((cmd & CmdSpecial) != 0)
            {
                var subtype = ReadU16LE(data, offset);
                var param = ReadU16LE(data, offset + 2);
                if (subtype == SpecialColorChange)
                {
                    stitches.Push(x, y, EmbroideryCommand.ColorChange);
                    colorIds.Add(param & 0xff);
                }
                else if (subtype == SpecialTrim)
                {
                    stitches.Push(x, y, EmbroideryCommand.Trim);
                }
                else if (subtype == SpecialEnd)
                {
                    stitches.Push(x, y, EmbroideryCommand.End);
                    ended = true;
                }
                continue;
            }
            x += ReadS16LE(data, offset) / (double)UnitsPerTenthMm;
            y += ReadS16LE(data, offset + 2) / (double)UnitsPerTenthMm;
            stitches.Push(x, y, cmd == CmdJump ? EmbroideryCommand.Jump : EmbroideryCommand.Stitch);
        }
        if (!ended)
            stitches.Push(x, y, EmbroideryCommand.End);
        var threads = colorIds.Select((id, i) => new EmbroideryThread(
            DefaultThreadColors[i % DefaultThreadColors.Length],
            $"Color {i + 1}",
            id.ToString("X2", CultureInfo.InvariantCulture))).ToList();
        return new EmbroideryPattern(stitches.ToArray(), stitches.Count, threads);
    }

    // Five-byte records follow a fixed header and blank preview block.
    public static byte[] Write(EmbroideryPattern pattern, string? variant = null)
    {
        var records = new EmbroideryByteWriter(Math.Max(64, pattern.StitchCount * RecordSize));
        var recordCount = 0;
        var colorChanges = 0;
        var nextThread = 1;
        int px = 0, py = 0;
        void PushRaw(int dx, int dy, int cmd)
        {
            records.WriteU16LE(dx);
            records.WriteU16LE(dy);
            records.WriteU8(cmd);
            recordCount++;
        }
        void PushMove(int dx, int dy, int cmd)
        {
            while (Math.Abs(dx) > MaxDelta || Math.Abs(dy) > MaxDelta)
            {
                var sx = Math.Clamp(dx, -MaxDelta, MaxDelta);
                var sy = Math.Clamp(dy, -MaxDelta, MaxDelta);
                PushRaw(sx, sy, cmd);
                dx -= sx;
                dy -= sy;
            }
            PushRaw(dx, dy, cmd);
        }

        // Special records use 0x80 cmd with subtype and parameter words.
        for (var i = 0; i < pattern.StitchCount; i++)
        {
            var idx = i * StitchStride;
            var x = RoundInt(pattern.Stitches[idx]);
            var y = RoundInt(pattern.Stitches[idx + 1]);
            var command = (EmbroideryCommand)pattern.Stitches[idx + 2];
            if (command is EmbroideryCommand.Stitch or EmbroideryCommand.Jump or EmbroideryCommand.SequinEject)
            {
                PushMove((x - px) * UnitsPerTenthMm, (y - py) * UnitsPerTenthMm,
                    command == EmbroideryCommand.Stitch ? 0x00 : CmdJump);
                px = x;
                py = y;
            }
            else if (command is EmbroideryCommand.ColorChange or EmbroideryCommand.Stop)
            {
                PushRaw(SpecialColorChange, ColorId(nextThread < pattern.Threads.Count ? pattern.Threads[nextThread] : null, nextThread), CmdSpecial);
                colorChanges++;
                nextThread++;
            }
            else if (command == EmbroideryCommand.Trim)
            {
                PushRaw(SpecialTrim, 0, CmdSpecial);
            }
            else if (command == EmbroideryCommand.End)
            {
                break;
            }
        }
        var output = new EmbroideryByteWriter(DataOffset + recordCount * RecordSize);
        output.WriteU32LE(1);
        output.WriteU32LE(0);
        output.WriteU32LE(275968);
        output.WriteU32LE(0);
        output.WriteU32LE(0);
        output.WriteU32LE(60);
        output.WriteU32LE(DataOffset);
        output.WriteU32LE(0);
        output.WritePadding(0x3c - 0x20);
        foreach (var offset in new[] { 160, 230, 260, 460, 480, 630, 1024, 1075 })
            output.WriteU32LE(offset);
        output.WritePadding(0xa0 - 0x5c);
        output.WriteU32LE(recordCount);
        output.WriteU32LE(127);
        output.WritePadding(0xbd - 0xa8);
        output.WriteU8(1);
        output.WriteU8(ColorId(pattern.Threads.Count > 0 ? pattern.Threads[0] : null, 0));
        output.WritePadding(0xe6 - 0xbf);
        output.WriteBytes([0x0f, 0x27, 0x06, 0x07, 0x01]);
        output.WritePadding(0x104 - 0xeb);
        output.WriteBytes([0x0d, 0x07, 0x27]);
        output.WritePadding(0x413 - 0x107);
        output.WriteU8(colorChanges & 0xff);
        output.WritePadding(0x433 - 0x414);
        output.WriteU8(1);
        output.WriteU8(0);
        output.WriteBytes([0x0f, 0x42, 0x4d, 0xf6, 0x25]);
        output.WritePadding(6);
        output.WriteU32LE(1078);
        output.WriteU32LE(40);
        output.WriteU32LE(96);
        output.WriteU32LE(90);
        output.WriteBytes([0x01, 0x00, 0x08, 0x00, 0x00, 0x00, 0x00, 0x00]);
        output.WriteU32LE(PreviewSize);

        // A 256-entry BGRX display palette fills the fixed header slot.
        output.WritePadding(0x465 - 0x45c);
        output.WriteU8(1);
        output.WritePadding(0x46c - 0x466);
        for (var i = 0; i < PaletteHex.Length; i += 6)
        {
            output.WriteU8(int.Parse(PaletteHex.AsSpan(i, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
            output.WriteU8(int.Parse(PaletteHex.AsSpan(i + 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
            output.WriteU8(int.Parse(PaletteHex.AsSpan(i + 4, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
            output.WriteU8(0);
        }
        output.WritePadding(PreviewSize, 0x0f);

        // Preview area uses a blank 0x0F background before records.
        output.WriteBytes(records.ToArray());
        return output.ToArray();
    }

    private static int ColorId(EmbroideryThread? thread, int index)
    {
        if (thread?.Catalog is { Length: >= 1 and <= 2 } catalog &&
            catalog.All(Uri.IsHexDigit) &&
            byte.TryParse(catalog, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var value))
            return value;
        return (index + 1) & 0xff;
    }
}
