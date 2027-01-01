// Low-level readers and encodings for SPSS Viewer (.spv) output detail members.

using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using Filee.Core.Conversion;

namespace Filee.Engines.Spv;

/// <summary>A string still encoded as bytes; decoded once the table's character set is known.</summary>
internal readonly record struct SpvText(byte[] Buffer, int Offset, int Length)
{
    public string Decode(Encoding fallback) => SpvEncoding.Decode(Buffer.AsSpan(Offset, Length), fallback);
}

/// <summary>Character encodings declared by SPSS output tables.</summary>
internal static class SpvEncoding
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, throwOnInvalidBytes: true);

    static SpvEncoding() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    /// <summary>The table's declared code page, or Windows-1252 when it can't be resolved.</summary>
    public static Encoding Resolve(string? charset, string? locale)
    {
        foreach (var name in new[] { charset, CharsetFromLocale(locale) })
        {
            if (TryGet(name) is { } encoding)
                return encoding;
        }
        return TryGet("windows-1252") ?? Encoding.Latin1;
    }

    /// <summary>A string is UTF-8 when it is valid UTF-8 (SPSS often writes UTF-8 despite another declared charset).</summary>
    public static string Decode(ReadOnlySpan<byte> bytes, Encoding fallback)
    {
        if (bytes.IsEmpty)
            return "";
        try
        {
            return StrictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return fallback.GetString(bytes);
        }
    }

    private static string? CharsetFromLocale(string? locale)
    {
        if (string.IsNullOrEmpty(locale))
            return null;
        var dot = locale.LastIndexOf('.');
        return dot >= 0 && dot + 1 < locale.Length ? locale[(dot + 1)..] : null;
    }

    private static Encoding? TryGet(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return null;
        var trimmed = name.Trim();
        if (trimmed.StartsWith('"') && trimmed.EndsWith('"') && trimmed.Length > 1)
            trimmed = trimmed[1..^1];
        try
        {
            return Encoding.GetEncoding(trimmed);
        }
        catch (ArgumentException)
        {
            // The names used in files don't always match .NET's spelling.
        }
        var normalized = Normalize(trimmed);
        if (normalized is null)
            return null;
        try
        {
            return Encoding.GetEncoding(normalized);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private static string? Normalize(string name)
    {
        var upper = name.ToUpperInvariant().Replace('_', '-');
        if (upper.StartsWith("ISO-8859-", StringComparison.Ordinal) || upper.StartsWith("ISO8859-", StringComparison.Ordinal))
        {
            var dash = upper.LastIndexOf('-');
            var rest = upper[(dash + 1)..];
            var colon = rest.IndexOf(':');
            if (colon >= 0)
                rest = rest[..colon];
            if (int.TryParse(rest, NumberStyles.None, CultureInfo.InvariantCulture, out var part))
                return part == 1 ? "windows-1252" : $"iso-8859-{part}";
        }
        if (upper.StartsWith("WINDOWS-", StringComparison.Ordinal) || upper.StartsWith("CP", StringComparison.Ordinal))
        {
            var digits = upper.StartsWith("WINDOWS-", StringComparison.Ordinal) ? upper["WINDOWS-".Length..] : upper[2..];
            if (int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var cp))
                return $"windows-{cp}";
        }
        return null;
    }
}

/// <summary>Little- and big-endian reads over one detail member, refusing truncated or oversized data.</summary>
internal sealed class SpvBinary
{
    /// <summary>Largest single string accepted from a detail member.</summary>
    private const int MaxStringBytes = 64 * 1024 * 1024;

    public SpvBinary(byte[] buffer, int offset = 0)
    {
        Buffer = buffer;
        Position = offset;
    }

    public byte[] Buffer { get; }

    public int Position { get; set; }

    public int Remaining => Buffer.Length - Position;

    public bool AtEnd => Position >= Buffer.Length;

    public byte PeekByte() => PeekByte(0);

    public byte PeekByte(int ahead)
    {
        var at = Position + ahead;
        if (at < 0 || at >= Buffer.Length)
            throw Truncated();
        return Buffer[at];
    }

    public byte Byte()
    {
        Need(1);
        return Buffer[Position++];
    }

    public byte[] Bytes(int count)
    {
        if (count < 0)
            throw Refused("negative length");
        Need(count);
        var value = Buffer.AsSpan(Position, count).ToArray();
        Position += count;
        return value;
    }

    public void Skip(int count)
    {
        if (count < 0)
            throw Refused("negative skip");
        Need(count);
        Position += count;
    }

    public void SkipTo(int end)
    {
        if (end < Position || end > Buffer.Length)
            throw Truncated();
        Position = end;
    }

    public short Int16()
    {
        Need(2);
        var value = BinaryPrimitives.ReadInt16LittleEndian(Buffer.AsSpan(Position, 2));
        Position += 2;
        return value;
    }

    public ushort UInt16()
    {
        Need(2);
        var value = BinaryPrimitives.ReadUInt16LittleEndian(Buffer.AsSpan(Position, 2));
        Position += 2;
        return value;
    }

    public int Int32()
    {
        Need(4);
        var value = BinaryPrimitives.ReadInt32LittleEndian(Buffer.AsSpan(Position, 4));
        Position += 4;
        return value;
    }

    public uint UInt32()
    {
        Need(4);
        var value = BinaryPrimitives.ReadUInt32LittleEndian(Buffer.AsSpan(Position, 4));
        Position += 4;
        return value;
    }

    public uint UInt32Big()
    {
        Need(4);
        var value = BinaryPrimitives.ReadUInt32BigEndian(Buffer.AsSpan(Position, 4));
        Position += 4;
        return value;
    }

    public long Int64()
    {
        Need(8);
        var value = BinaryPrimitives.ReadInt64LittleEndian(Buffer.AsSpan(Position, 8));
        Position += 8;
        return value;
    }

    public float Float()
    {
        Need(4);
        var value = BinaryPrimitives.ReadSingleLittleEndian(Buffer.AsSpan(Position, 4));
        Position += 4;
        return value;
    }

    public double Double()
    {
        Need(8);
        var value = BinaryPrimitives.ReadDoubleLittleEndian(Buffer.AsSpan(Position, 8));
        Position += 8;
        return value;
    }

    /// <summary>Reads a 32-bit length followed by that many bytes, without decoding them yet.</summary>
    public SpvText Text()
    {
        var length = Int32();
        if (length < 0)
            throw Refused($"negative string length {length}");
        if (length > MaxStringBytes)
            throw TooLarge($"a string of {length:N0} bytes");
        Need(length);
        var text = new SpvText(Buffer, Position, length);
        Position += length;
        return text;
    }

    /// <summary>Reads a 32-bit-length string decoded as ASCII for identifiers such as a locale or charset.</summary>
    public string AsciiString()
    {
        var length = Int32();
        if (length < 0 || length > 4096)
            throw Refused($"invalid identifier string length {length}");
        Need(length);
        var value = Encoding.ASCII.GetString(Buffer, Position, length);
        Position += length;
        return value;
    }

    /// <summary>Reads a 32-bit-length UTF-8 or fallback-encoded string immediately.</summary>
    public string String(Encoding fallback)
    {
        var text = Text();
        return text.Decode(fallback);
    }

    public int Count(string what, int max)
    {
        var count = Int32();
        if (count < 0 || count > max)
            throw Refused($"invalid {what} count {count}");
        return count;
    }

    public int EndOfBlock(string what)
    {
        var start = Position;
        var length = Int32();
        if (length < 0 || length > Remaining)
            throw Truncated();
        return start + 4 + length;
    }

    public void Expect(byte value, string what)
    {
        var actual = Byte();
        if (actual != value)
            throw Refused($"unexpected {what} byte 0x{actual:x2}");
    }

    public void ExpectLittleEndianOne(string what)
    {
        Need(4);
        if (Buffer[Position] != 0 || Buffer[Position + 1] != 0 || Buffer[Position + 2] != 0 || Buffer[Position + 3] != 1)
            throw Refused($"unexpected {what} endianness");
        Position += 4;
    }

    public void Need(int count)
    {
        if (count < 0 || Position + count > Buffer.Length)
            throw Truncated();
    }

    public static ConversionRefusedException Refused(string detail) =>
        new("error.unsupported_source", $"The SPSS output data is damaged or uses an unsupported variant: {detail}.");

    public static ConversionRefusedException Truncated() => Refused("unexpected end of data");

    public static ConversionRefusedException TooLarge(string detail) => new("error.document_too_large", detail);
}
