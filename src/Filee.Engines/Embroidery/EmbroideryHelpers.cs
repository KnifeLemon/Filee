// Binary read helpers, stitch buffer and colour utilities shared by embroidery parsers.

using System.Text;

namespace Filee.Engines.Embroidery;

/// <summary>Constants and colour helpers used across embroidery formats.</summary>
internal static class EmbroideryHelpers
{
    public const int StitchStride = 3;
    public const double PcScale = 5.0 / 3.0;
    public const double TenthMmPerInch = 254;

    public static readonly string[] DefaultThreadColors =
    [
        "#FF0000", "#FFA500", "#006400", "#FF69B4", "#8B4513", "#00008B",
        "#008080", "#8B0000", "#708090", "#1E90FF", "#00FF7F", "#FFFF00",
    ];

    public static readonly Dictionary<string, EmbroideryCommand> CommandMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["STITCH"] = EmbroideryCommand.Stitch,
        ["MOVE"] = EmbroideryCommand.Jump,
        ["JUMP"] = EmbroideryCommand.Jump,
        ["TRIM"] = EmbroideryCommand.Trim,
        ["STOP"] = EmbroideryCommand.Stop,
        ["COLOR_CHANGE"] = EmbroideryCommand.ColorChange,
        ["NEEDLE_SET"] = EmbroideryCommand.ColorChange,
        ["SEQUIN_EJECT"] = EmbroideryCommand.SequinEject,
        ["SEQUIN_MODE"] = EmbroideryCommand.SequinMode,
        ["END"] = EmbroideryCommand.End,
    };

    // JavaScript Math.round rounds halves towards positive infinity.
    public static double Round(double value) => Math.Floor(value + 0.5);

    public static int RoundInt(double value) => (int)Math.Floor(value + 0.5);

    public static byte ReadU8(byte[] data, int offset) => Check(data, offset, 1)[offset];

    public static sbyte ReadS8(byte[] data, int offset) => unchecked((sbyte)Check(data, offset, 1)[offset]);

    public static ushort ReadU16LE(byte[] data, int offset)
    {
        var span = Check(data, offset, 2);
        return (ushort)(span[offset] | (span[offset + 1] << 8));
    }

    public static short ReadS16LE(byte[] data, int offset) => unchecked((short)ReadU16LE(data, offset));

    public static int ReadU24LE(byte[] data, int offset)
    {
        var span = Check(data, offset, 3);
        return span[offset] | (span[offset + 1] << 8) | (span[offset + 2] << 16);
    }

    public static int ReadS24LE(byte[] data, int offset) => SignExtend(ReadU24LE(data, offset), 0x800000, 0x1000000);

    // Big-endian readers mirror the little-endian helpers above.
    public static ushort ReadU16BE(byte[] data, int offset)
    {
        var span = Check(data, offset, 2);
        return (ushort)((span[offset] << 8) | span[offset + 1]);
    }

    public static short ReadS16BE(byte[] data, int offset) => unchecked((short)ReadU16BE(data, offset));

    public static int ReadU24BE(byte[] data, int offset)
    {
        var span = Check(data, offset, 3);
        return (span[offset] << 16) | (span[offset + 1] << 8) | span[offset + 2];
    }

    public static int ReadS24BE(byte[] data, int offset) => SignExtend(ReadU24BE(data, offset), 0x800000, 0x1000000);

    public static uint ReadU32LE(byte[] data, int offset)
    {
        var span = Check(data, offset, 4);
        return (uint)(span[offset] | (span[offset + 1] << 8) | (span[offset + 2] << 16) | (span[offset + 3] << 24));
    }

    public static int ReadS32LE(byte[] data, int offset) => unchecked((int)ReadU32LE(data, offset));

    public static uint ReadU32BE(byte[] data, int offset)
    {
        var span = Check(data, offset, 4);
        return (uint)((span[offset] << 24) | (span[offset + 1] << 16) | (span[offset + 2] << 8) | span[offset + 3]);
    }

    public static int ReadS32BE(byte[] data, int offset) => unchecked((int)ReadU32BE(data, offset));

    // Fixed-width Latin1 strings stop at the first null byte.
    public static string ReadString(byte[] data, int offset, int length)
    {
        var span = Check(data, offset, length);
        var end = Math.Min(offset + length, data.Length);
        for (var i = offset; i < end; i++)
            if (span[i] == 0)
                return Encoding.Latin1.GetString(span, offset, i - offset);
        return Encoding.Latin1.GetString(span, offset, end - offset);
    }

    // Packed 12-bit and 7-bit displacements need sign extension.
    public static int Signed12(int value)
    {
        value &= 0xfff;
        return value > 0x7ff ? value - 0x1000 : value;
    }

    public static int Signed7(int value) => value > 63 ? value - 128 : value;

    // Non-hex and multicolor values resolve safely to black or their first stop.
    public static (int R, int G, int B) HexToRgb(string? hex)
    {
        var raw = hex ?? "";
        if (raw.StartsWith("multicolor:", StringComparison.OrdinalIgnoreCase))
        {
            var rest = raw.Split(':');
            raw = rest.Length > 1 ? rest[1].Split(',')[0] : "";
        }
        raw = raw.Trim().TrimStart('#');
        if (raw.Length == 3)
            raw = $"{raw[0]}{raw[0]}{raw[1]}{raw[1]}{raw[2]}{raw[2]}";
        if (raw.Length != 6 || !raw.All(Uri.IsHexDigit))
            return (0, 0, 0);
        return (
            Convert.ToInt32(raw[..2], 16),
            Convert.ToInt32(raw.Substring(2, 2), 16),
            Convert.ToInt32(raw.Substring(4, 2), 16));
    }

    public static string RgbToHex(int r, int g, int b) =>
        $"#{(Math.Clamp(r, 0, 255) << 16 | Math.Clamp(g, 0, 255) << 8 | Math.Clamp(b, 0, 255)):X6}";

    public static string NormalizeHexColor(string? color, string fallback = "#FF0000")
    {
        var trimmed = color?.Trim();
        if (string.IsNullOrEmpty(trimmed))
            return fallback;
        if (trimmed.StartsWith("multicolor:", StringComparison.OrdinalIgnoreCase))
            return trimmed;
        if (trimmed.Length is not (4 or 7) || trimmed[0] != '#' || !trimmed.Skip(1).All(Uri.IsHexDigit))
            return fallback;
        var raw = trimmed[1..];
        if (raw.Length == 3)
            raw = $"{raw[0]}{raw[0]}{raw[1]}{raw[1]}{raw[2]}{raw[2]}";
        return $"#{raw.ToUpperInvariant()}";
    }

    public static string ColorOf(EmbroideryThread thread) => thread.Color;

    // DST-style headers use two-letter prefixes on CR or LF terminated lines.
    public static void ParseDstHeader(byte[] data, Dictionary<string, string?> metadata, List<EmbroideryThread> threads)
    {
        var start = 0;
        var limit = Math.Min(512, data.Length);
        for (var i = 0; i < limit; i++)
        {
            if (data[i] != 13 && data[i] != 10)
                continue;

            // DST-style headers use two-letter prefixes on CR or LF terminated lines.
            if (i > start)
            {
                var line = Encoding.UTF8.GetString(data, start, i - start).Trim();
                if (line.Length > 3)
                {
                    var prefix = line[..2].Trim();
                    var value = line[3..].Trim();
                    if (prefix == "LA")
                        metadata["name"] = value;
                    else if (prefix == "AU")
                        metadata["author"] = value;
                    else if (prefix == "CP")
                        metadata["copyright"] = value;
                    else if (prefix == "TC")
                    {
                        var parts = value.Split(',').Select(s => s.Trim()).ToArray();
                        if (parts.Length >= 3)
                            threads.Add(new EmbroideryThread("#" + parts[0], parts[1], parts[2]));
                    }
                    else
                        metadata[prefix] = value;
                }
            }
            start = i + 1;
        }
    }

    // Bounds use positional stitches only; End and Trim can carry stale coordinates.
    public static EmbroideryBounds CalcBounds(float[] stitches, int count)
    {
        if (count == 0)
            return new EmbroideryBounds(0, 0, 100, 100);

        var minX = double.PositiveInfinity;
        var minY = double.PositiveInfinity;
        var maxX = double.NegativeInfinity;
        var maxY = double.NegativeInfinity;

        for (var i = 0; i < count; i++)
        {
            var idx = i * StitchStride;
            var command = (EmbroideryCommand)stitches[idx + 2];
            if (command is not (EmbroideryCommand.Stitch or EmbroideryCommand.Jump or EmbroideryCommand.SequinEject))
                continue;
            var x = stitches[idx];
            var y = stitches[idx + 1];
            if (!double.IsFinite(x) || !double.IsFinite(y))
                continue;
            minX = Math.Min(minX, x);
            maxX = Math.Max(maxX, x);
            minY = Math.Min(minY, y);
            maxY = Math.Max(maxY, y);
        }

        if (!double.IsFinite(minX) || !double.IsFinite(minY) || !double.IsFinite(maxX) || !double.IsFinite(maxY))
            return new EmbroideryBounds(0, 0, 100, 100);
        if (minX == maxX)
            maxX = minX + 100;
        if (minY == maxY)
            maxY = minY + 100;
        return new EmbroideryBounds(minX, minY, maxX, maxY);
    }

    /// <summary>Requires a zero-filled header of <paramref name="length"/> bytes.</summary>
    public static void RequireZeroHeader(byte[] data, int length)
    {
        if (data.Length < length)
            throw new InvalidDataException("Embroidery file too short.");
        for (var i = 0; i < length; i++)
            if (data[i] != 0)
                throw new InvalidDataException("Embroidery header must be zero-filled.");
    }

    /// <summary>Validates a 32-bit file offset before it is narrowed to <see cref="int"/> and used to index data.</summary>
    public static int CheckedOffset(uint value, int length)
    {
        if (value > (uint)length)
            throw new InvalidDataException("Invalid offset in embroidery file.");
        return (int)value;
    }

    /// <summary>Validates a 32-bit count against the largest possible number of records left in the file.</summary>
    public static int CheckedCount(uint value, int maxRecords)
    {
        if (value > (uint)Math.Max(0, maxRecords))
            throw new InvalidDataException("Invalid record count in embroidery file.");
        return (int)value;
    }

    private static byte[] Check(byte[] data, int offset, int byteLength)
    {
        if (offset < 0 || byteLength < 0 || offset > data.Length - byteLength)
            throw new InvalidDataException($"Binary read out of bounds at offset {offset} for {byteLength} bytes.");
        return data;
    }

    private static int SignExtend(int value, int signBit, int modulus) => value >= signBit ? value - modulus : value;
}

/// <summary>Growing flat stitch triplet buffer avoiding per-stitch allocations.</summary>
internal sealed class EmbroideryStitchBuffer
{
    private const int MaxCommands = 2_000_000;
    private const int MaxCapacity = MaxCommands * EmbroideryHelpers.StitchStride;

    public EmbroideryStitchBuffer(int initialCapacity = 10000)
    {
        // A damaged header can hold a huge offset or count: clamp the pre-allocation instead of trusting it.
        var safe = Math.Clamp(initialCapacity, 1, MaxCommands);
        Data = new float[safe * EmbroideryHelpers.StitchStride];
    }

    public float[] Data { get; set; }
    public int Count { get; set; }

    public void Push(double x, double y, EmbroideryCommand command)
    {
        if ((Count + 1) * EmbroideryHelpers.StitchStride > Data.Length)
        {
            var nextLength = Math.Min(Data.Length * 2L, MaxCapacity);
            if (nextLength <= Data.Length)
                throw new InvalidDataException($"Stitch buffer exceeded maximum of {MaxCapacity / EmbroideryHelpers.StitchStride} stitches.");

            // Buffer doubles until it reaches the stitch cap.
            var grown = new float[(int)nextLength];
            Array.Copy(Data, grown, Data.Length);
            Data = grown;
        }
        var idx = Count * EmbroideryHelpers.StitchStride;
        Data[idx] = (float)x;

        // Triplets store x, y and the command code as floats.
        Data[idx + 1] = (float)y;
        Data[idx + 2] = (int)command;
        Count++;
    }

    public float[] ToArray()
    {
        var result = new float[Count * EmbroideryHelpers.StitchStride];
        Array.Copy(Data, result, result.Length);
        return result;
    }
}
