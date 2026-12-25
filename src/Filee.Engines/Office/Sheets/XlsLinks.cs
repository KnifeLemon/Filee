// The hyperlinks of an Excel 97–2003 sheet: the HLINK record ([MS-XLS] 2.4.140) with the Hyperlink Object of
// [MS-OSHARED] 2.3.7.1 (its flags, a URL or file moniker for the address, the place in the document) and the
// HLINKTOOLTIP record (2.4.141) after it.

using System.Buffers.Binary;
using System.Text;

namespace Filee.Engines.Office.Sheets;

internal static class XlsLinks
{
    private const int HasMoniker = 0x01, IsAbsolute = 0x02, HasLocation = 0x08, HasDisplayName = 0x10, HasFrame = 0x80, MonikerAsString = 0x100;

    /// <summary>{79EAC9D0-BAF9-11CE-8C82-00AA004BA90B}: the component that saves hyperlinks.</summary>
    private static readonly byte[] Hyperlink = [0xD0, 0xC9, 0xEA, 0x79, 0xF9, 0xBA, 0xCE, 0x11, 0x8C, 0x82, 0x00, 0xAA, 0x00, 0x4B, 0xA9, 0x0B];

    /// <summary>{79EAC9E0-BAF9-11CE-8C82-00AA004BA90B}: a URL moniker.</summary>
    private static readonly byte[] UrlMoniker = [0xE0, 0xC9, 0xEA, 0x79, 0xF9, 0xBA, 0xCE, 0x11, 0x8C, 0x82, 0x00, 0xAA, 0x00, 0x4B, 0xA9, 0x0B];

    /// <summary>{00000303-0000-0000-C000-000000000046}: a file moniker.</summary>
    private static readonly byte[] FileMoniker = [0x03, 0x03, 0, 0, 0, 0, 0, 0, 0xC0, 0, 0, 0, 0, 0, 0, 0x46];

    /// <summary>The range, address, place and (none yet) tooltip of an HLINK record; an address it can't read is "?:". Null for a record cut short.</summary>
    public static (CellRange Range, string? Address, string? Location, string? Tooltip)? Read(ReadOnlySpan<byte> data)
    {
        if (data.Length < 32 || !data.Slice(8, 16).SequenceEqual(Hyperlink))
            return null;
        var range = Range(data);
        var flags = I32(data, 28);
        var at = 32;
        if (range.Bottom < range.Top || range.Right < range.Left
            || (flags & HasDisplayName) != 0 && Text(data, ref at) is null || (flags & HasFrame) != 0 && Text(data, ref at) is null)
            return null;
        string? address = null;
        if ((flags & (HasMoniker | MonikerAsString)) == (HasMoniker | MonikerAsString))
        {
            if ((address = Text(data, ref at)) is null)
                return null;
        }
        else if ((flags & HasMoniker) != 0)
        {
            address = Moniker(data, ref at) ?? "?:";
            if (at < 0)
                return (range, address, null, null); // a kind of address whose end isn't known: nor is the place after it
        }
        var location = (flags & HasLocation) != 0 ? Text(data, ref at) : null;
        return (range, address, location, null);
    }

    /// <summary>The range and text of an HLINKTOOLTIP record, or null.</summary>
    public static (CellRange Range, string Text)? Tooltip(ReadOnlySpan<byte> data) =>
        data.Length < 12 ? null : (Range(data[2..]), Encoding.Unicode.GetString(data[10..(data.Length & ~1)]).TrimEnd('\0'));

    private static CellRange Range(ReadOnlySpan<byte> data) => new(U16(data, 0), U16(data, 4), U16(data, 2), U16(data, 6));

    /// <summary>A HyperlinkString: its length in characters with the null at its end, UTF-16.</summary>
    private static string? Text(ReadOnlySpan<byte> data, ref int at)
    {
        if (at + 4 > data.Length || I32(data, at) is var count && (count < 0 || count > (data.Length - at - 4) / 2))
            return null;
        var text = Encoding.Unicode.GetString(data.Slice(at + 4, count * 2));
        at += 4 + count * 2;
        return text.IndexOf('\0') is >= 0 and var end ? text[..end] : text;
    }

    /// <summary>The address of a URL or file moniker; null when it can't be read, with <paramref name="at"/> -1 when its end isn't known either.</summary>
    private static string? Moniker(ReadOnlySpan<byte> data, ref int at)
    {
        var start = at + 16;
        at = -1;
        if (start + 6 > data.Length)
            return null;
        var kind = data.Slice(start - 16, 16);
        if (kind.SequenceEqual(UrlMoniker))
        {
            var length = I32(data, start);
            if (length < 0 || length > data.Length - start - 4)
                return null;
            at = start + 4 + length;
            var url = Encoding.Unicode.GetString(data.Slice(start + 4, length & ~1));
            return url.IndexOf('\0') is >= 0 and var end ? url[..end] : url;
        }
        if (!kind.SequenceEqual(FileMoniker))
            return null;
        var up = U16(data, start);
        var bytes = I32(data, start + 2);
        var next = start + 6L + bytes;
        if (bytes < 0 || next + 28 > data.Length)
            return null;
        var path = data.Slice(start + 6, bytes);
        if (path.IndexOf((byte)0) is >= 0 and var stop)
            path = path[..stop];
        var size = I32(data, (int)next + 24);
        if (size < 0 || size > data.Length - next - 28)
            return null;
        at = (int)next + 28 + size;
        string text;
        if (size >= 6 && I32(data, (int)next + 28) is >= 0 and var wide && wide <= size - 6)
            text = Encoding.Unicode.GetString(data.Slice((int)next + 34, wide & ~1));
        else if (path.IndexOfAnyExceptInRange((byte)0x20, (byte)0x7E) < 0)
            text = Encoding.Latin1.GetString(path);
        else
            return null; // in the character set of the PC that wrote it, which the file doesn't name
        // A percent sign is one of the name's own; the address is a URI from here on.
        text = text.Replace("%", "%25", StringComparison.Ordinal).Replace("#", "%23", StringComparison.Ordinal);
        return up is > 0 and < 256 && !text.StartsWith("..", StringComparison.Ordinal) ? string.Concat(Enumerable.Repeat("../", up)) + text : text;
    }

    /// <summary>The HLINK record's data for a link on <paramref name="range"/> (inside BIFF8's sheet), or null for an address too long for it.</summary>
    /// <param name="location">The place in the workbook, or in the document at the link's address, as Excel writes it.</param>
    public static byte[]? Write(CellRange range, string? address, string? location)
    {
        var data = new List<byte>(256);
        data.AddRange(Ref(range));
        data.AddRange(Hyperlink);
        data.AddRange(U32(2)); // the structure's version
        var flags = location is null ? 0 : HasLocation;
        if (address is not null)
            flags |= HasMoniker | (SheetLinks.IsRelative(address) ? 0 : IsAbsolute);
        data.AddRange(U32(flags));
        if (address is not null && SheetLinks.WindowsPath(address) is { } path)
        {
            var up = 0;
            for (; path.StartsWith(@"..\", StringComparison.Ordinal); up++)
                path = path[3..];
            var ascii = path.All(ch => ch is >= ' ' and <= '~');
            var bytes = Encoding.Latin1.GetBytes(ascii ? path : string.Concat(path.Select(ch => ch is >= ' ' and <= '~' ? ch : '_')));
            var server = path.StartsWith(@"\\", StringComparison.Ordinal) ? path.IndexOf('\\', 2) is > 0 and var end ? end : path.Length : 0xFFFF;
            data.AddRange(FileMoniker);
            data.AddRange(U16(up));
            data.AddRange(U32(bytes.Length + 1));
            data.AddRange(bytes);
            data.Add(0);
            data.AddRange(U16(server));
            data.AddRange(U16(0xDEAD));
            data.AddRange(new byte[20]);
            if (ascii)
            {
                data.AddRange(U32(0));
            }
            else
            {
                data.AddRange(U32(path.Length * 2 + 6));
                data.AddRange(U32(path.Length * 2));
                data.AddRange(U16(3));
                data.AddRange(Encoding.Unicode.GetBytes(path));
            }
        }
        else if (address is not null)
        {
            data.AddRange(UrlMoniker);
            data.AddRange(U32(address.Length * 2 + 2));
            data.AddRange(Encoding.Unicode.GetBytes(address + '\0'));
        }
        if (location is not null)
        {
            data.AddRange(U32(location.Length + 1));
            data.AddRange(Encoding.Unicode.GetBytes(location + '\0'));
        }
        return data.Count > 8_224 ? null : [.. data];
    }

    /// <summary>The HLINKTOOLTIP record's data.</summary>
    public static byte[] WriteTooltip(CellRange range, string text) => [.. U16(0x0800), .. Ref(range), .. Encoding.Unicode.GetBytes(text + '\0')];

    private static byte[] Ref(CellRange range) => [.. U16(range.Top), .. U16(range.Bottom), .. U16(range.Left), .. U16(range.Right)];

    private static int U16(ReadOnlySpan<byte> data, int at) => BinaryPrimitives.ReadUInt16LittleEndian(data[at..]);

    private static int I32(ReadOnlySpan<byte> data, int at) => BinaryPrimitives.ReadInt32LittleEndian(data[at..]);

    private static byte[] U16(int value) => [(byte)value, (byte)(value >> 8)];

    private static byte[] U32(int value) => [(byte)value, (byte)(value >> 8), (byte)(value >> 16), (byte)(value >> 24)];
}
