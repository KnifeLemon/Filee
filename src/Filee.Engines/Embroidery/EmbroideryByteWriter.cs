// Binary write helpers shared by the ported embroidery format writers.

using System.Text;
using static Filee.Engines.Embroidery.EmbroideryHelpers;

namespace Filee.Engines.Embroidery;

/// <summary>Growing binary buffer for embroidery file assembly.</summary>
internal sealed class EmbroideryByteWriter
{
    private byte[] _data;
    private int _pos;

    public EmbroideryByteWriter(int initialCapacity = 65536) => _data = new byte[Math.Max(1, initialCapacity)];

    public int Position => _pos;

    // Every primitive grows the backing buffer on demand and writes in its byte order.
    public void WriteU8(int value)
    {
        Ensure(1);
        _data[_pos++] = (byte)value;
    }

    public void WriteS8(int value) => WriteU8(unchecked(value));

    public void WriteU16LE(int value)
    {
        Ensure(2);
        _data[_pos++] = (byte)value;
        _data[_pos++] = (byte)(value >> 8);
    }

    public void WriteU16BE(int value)
    {
        Ensure(2);
        _data[_pos++] = (byte)(value >> 8);
        _data[_pos++] = (byte)value;
    }

    public void WriteU24BE(int value)
    {
        Ensure(3);
        _data[_pos++] = (byte)(value >> 16);
        _data[_pos++] = (byte)(value >> 8);
        _data[_pos++] = (byte)value;
    }

    public void WriteU24LE(int value)
    {
        Ensure(3);
        _data[_pos++] = (byte)value;
        _data[_pos++] = (byte)(value >> 8);
        _data[_pos++] = (byte)(value >> 16);
    }

    // Four-byte primitives write unsigned values in their byte order.

    // Four-byte primitives write unsigned values in their byte order.
    public void WriteU32LE(long value)
    {
        Ensure(4);
        _data[_pos++] = (byte)value;
        _data[_pos++] = (byte)(value >> 8);
        _data[_pos++] = (byte)(value >> 16);
        _data[_pos++] = (byte)(value >> 24);
    }

    public void WriteS32LE(int value) => WriteU32LE(uint.CreateChecked(value));

    public void WriteU32BE(long value)
    {
        Ensure(4);
        _data[_pos++] = (byte)(value >> 24);
        _data[_pos++] = (byte)(value >> 16);
        _data[_pos++] = (byte)(value >> 8);
        _data[_pos++] = (byte)value;
    }

    public void WriteS32BE(int value) => WriteU32BE(uint.CreateChecked(value));

    public void WriteBytes(ReadOnlySpan<byte> bytes)
    {
        Ensure(bytes.Length);
        bytes.CopyTo(_data.AsSpan(_pos));
        _pos += bytes.Length;
    }

    public void WriteString(string text) => WriteBytes(Encoding.Latin1.GetBytes(text));

    public void WriteStringPadded(string text, int totalLength, int padByte = 0x20)
    {
        var clamped = text.Length > totalLength ? text[..totalLength] : text;
        WriteString(clamped);
        WritePadding(totalLength - clamped.Length, padByte);
    }

    public void WritePadding(int count, int padByte = 0)
    {
        Ensure(count);
        _data.AsSpan(_pos, count).Fill((byte)padByte);
        _pos += count;
    }

    // Patch methods backfill header fields once their final lengths are known.
    public void PatchU8(int offset, int value)
    {
        CheckPatch(offset, 1);
        _data[offset] = (byte)value;
    }

    // Patch methods backfill header fields once their final lengths are known.
    public void PatchU16LE(int offset, int value)
    {
        CheckPatch(offset, 2);
        _data[offset] = (byte)value;
        _data[offset + 1] = (byte)(value >> 8);
    }

    public void PatchU24LE(int offset, int value)
    {
        CheckPatch(offset, 3);
        _data[offset] = (byte)value;
        _data[offset + 1] = (byte)(value >> 8);
        _data[offset + 2] = (byte)(value >> 16);
    }

    public void PatchU32LE(int offset, long value)
    {
        CheckPatch(offset, 4);
        _data[offset] = (byte)value;
        _data[offset + 1] = (byte)(value >> 8);
        _data[offset + 2] = (byte)(value >> 16);
        _data[offset + 3] = (byte)(value >> 24);
    }

    public void PatchU32BE(int offset, long value)
    {
        CheckPatch(offset, 4);
        _data[offset] = (byte)(value >> 24);
        _data[offset + 1] = (byte)(value >> 16);
        _data[offset + 2] = (byte)(value >> 8);
        _data[offset + 3] = (byte)value;
    }

    // Distance patches store the byte count from the placeholder to the block end.
    public void PatchDistanceBE(int offset) => PatchU32BE(offset, _pos - offset - 4);

    public byte[] ToArray() => _data[.._pos];

    private void Ensure(int count)
    {
        if (_pos + count <= _data.Length)
            return;
        var length = _data.Length;
        while (length < _pos + count)
            length *= 2;
        Array.Resize(ref _data, length);
    }

    private void CheckPatch(int offset, int length)
    {
        if (offset < 0 || offset > _pos - length)
            throw new InvalidDataException($"Patch out of bounds at offset {offset} for {length} bytes.");
    }
}

/// <summary>Shared writer helpers including DST headers and palette matching.</summary>
internal static class EmbroideryWriterHelpers
{
    public static readonly Dictionary<EmbroideryCommand, string> CommandNames = new()
    {
        [EmbroideryCommand.Stitch] = "STITCH",
        [EmbroideryCommand.Jump] = "JUMP",
        [EmbroideryCommand.Trim] = "TRIM",
        [EmbroideryCommand.Stop] = "STOP",
        [EmbroideryCommand.End] = "END",
        [EmbroideryCommand.ColorChange] = "COLOR_CHANGE",
        [EmbroideryCommand.SequinMode] = "SEQUIN_MODE",
        [EmbroideryCommand.SequinEject] = "SEQUIN_EJECT",
    };

    public static int EncodeSigned24(int value) =>
        value < 0 ? (value + 0x1000000) & 0xffffff : value & 0xffffff;

    public static (int R, int G, int B) ThreadToRgb(EmbroideryThread thread) => EmbroideryHelpers.HexToRgb(thread.Color);

    public static int NearestPaletteIndex(EmbroideryThread thread, IReadOnlyList<EmbroideryThread?> palette, int startIndex = 0)
    {
        var (r1, g1, b1) = EmbroideryHelpers.HexToRgb(thread.Color);
        var bestIdx = startIndex;
        var bestDist = double.PositiveInfinity;
        for (var i = startIndex; i < palette.Count; i++)
        {
            var item = palette[i];
            if (item is null)
                continue;
            var (r2, g2, b2) = EmbroideryHelpers.HexToRgb(item.Color);
            var dr = r1 - r2;
            var dg = g1 - g2;
            var db = b1 - b2;
            var dist = dr * dr + 2 * dg * dg + db * db;
            if (dist < bestDist)
            {
                bestDist = dist;
                bestIdx = i;
            }
        }
        return bestIdx;
    }

    // The 512-byte header carries name, counts, extents and optional author or copyright lines.
    public static void WriteDstHeader(EmbroideryByteWriter buf, EmbroideryPattern pattern)
    {
        var rawName = pattern.Name ?? "";
        var name = rawName.Length > 16 ? rawName[..16] : rawName;
        var colorChanges = 0;
        for (var i = 0; i < pattern.StitchCount; i++)
        {
            var command = (EmbroideryCommand)pattern.Stitches[i * StitchStride + 2];
            if (command is EmbroideryCommand.ColorChange or EmbroideryCommand.Stop)
                colorChanges++;
        }
        var bounds = pattern.Bounds;
        var posX = Math.Min(99999, Math.Max(0, EmbroideryHelpers.RoundInt(bounds.MaxX)));
        var negX = Math.Min(99999, Math.Max(0, -EmbroideryHelpers.RoundInt(bounds.MinX)));
        var posY = Math.Min(99999, Math.Max(0, EmbroideryHelpers.RoundInt(bounds.MaxY)));
        var negY = Math.Min(99999, Math.Max(0, -EmbroideryHelpers.RoundInt(bounds.MinY)));
        var lastX = 0;
        var lastY = 0;
        for (var i = pattern.StitchCount - 1; i >= 0; i--)
        {
            var command = (EmbroideryCommand)pattern.Stitches[i * StitchStride + 2];
            if (command is EmbroideryCommand.Stitch or EmbroideryCommand.Jump)
            {
                lastX = EmbroideryHelpers.RoundInt(pattern.Stitches[i * StitchStride]);
                lastY = -EmbroideryHelpers.RoundInt(pattern.Stitches[i * StitchStride + 1]);
                break;
            }
        }
        var header = string.Concat(
            $"LA:{name.PadRight(16)}\r",
            $"ST:{pattern.StitchCount.ToString().PadLeft(7)}\r",
            $"CO:{colorChanges.ToString().PadLeft(3)}\r",
            $"+X:{posX.ToString().PadLeft(5)}\r",
            $"-X:{negX.ToString().PadLeft(5)}\r",
            $"+Y:{posY.ToString().PadLeft(5)}\r",
            $"-Y:{negY.ToString().PadLeft(5)}\r",
            $"AX:{(lastX >= 0 ? "+" : "-")}{Math.Abs(lastX).ToString().PadLeft(5)}\r",
            $"AY:{(lastY >= 0 ? "+" : "-")}{Math.Abs(lastY).ToString().PadLeft(5)}\r",
            "MX:+    0\r",
            "MY:+    0\r",
            "PD:******\r");
        pattern.Metadata.TryGetValue("author", out var authorValue);
        pattern.Metadata.TryGetValue("copyright", out var copyrightValue);
        var author = authorValue is null ? "" : authorValue.Length > 16 ? authorValue[..16] : authorValue;
        var copyright = copyrightValue is null ? "" : copyrightValue.Length > 16 ? copyrightValue[..16] : copyrightValue;

        // Optional author and copyright lines precede the 0x1A terminator and space padding.
        var extras = (author.Length > 0 ? $"AU:{author.PadRight(16)}\r" : "") +
            (copyright.Length > 0 ? $"CP:{copyright.PadRight(16)}\r" : "");
        buf.WriteString(header + extras);
        buf.WriteU8(0x1a);
        while (buf.Position < 512)
            buf.WriteU8(0x20);
    }

    // ST counts written records, including any split steps.
    public static void PatchDstStitchCount(EmbroideryByteWriter buf, int records)
    {
        var text = Math.Max(0, records).ToString().PadLeft(7)[^7..];
        for (var i = 0; i < text.Length; i++)
            buf.PatchU8(23 + i, text[i]);
    }

    public static void ForEachSplitDelta(
        double dx,
        double dy,
        double maxDelta,
        bool isJump,
        Action<double, double, bool> emit)
    {
        if (!double.IsFinite(dx) || !double.IsFinite(dy) || maxDelta <= 0)
            return;
        var maxAbs = Math.Max(Math.Abs(dx), Math.Abs(dy));
        if (maxAbs <= maxDelta)
        {

            // Small deltas emit as a single step without splitting.
            emit(dx, dy, isJump);
            return;
        }
        var steps = (int)Math.Ceiling(maxAbs / maxDelta);
        double prevX = 0, prevY = 0;
        for (var s = 1; s <= steps; s++)
        {
            var curX = EmbroideryHelpers.Round(dx * s / steps);
            var curY = EmbroideryHelpers.Round(dy * s / steps);

            // Intermediate chunks become jumps; the last keeps the final command.
            emit(curX - prevX, curY - prevY, s < steps || isJump);
            prevX = curX;
            prevY = curY;
        }

        // Subsequent chunks become jumps; only the last step keeps the final command.
    }
}
