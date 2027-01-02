// Reads Apple .strings files (localization tables of a Wallet pass: "key" = "value";) in the encodings passes use:
// UTF-16 with or without a byte order mark, UTF-8 with or without one, big-endian UTF-16, and the C-style escapes
// and comments of the format. A malformed entry is skipped; the rest of the table still applies.

using System.Globalization;
using System.Text;

namespace Filee.Engines.PkPass;

/// <summary>Parses pass.strings tables.</summary>
internal static class PkPassStrings
{
    /// <summary>The entries of a strings file; an empty table when the file is empty or has no valid entry.</summary>
    public static IReadOnlyDictionary<string, string> Parse(byte[] bytes)
    {
        var text = Decode(bytes);
        var table = new Dictionary<string, string>(StringComparer.Ordinal);
        var i = 0;
        while (i < text.Length)
        {
            SkipSpace(text, ref i);
            if (i >= text.Length)
                break;
            if (!TryToken(text, ref i, out var key))
            {
                i++;
                continue;
            }
            SkipSpace(text, ref i);
            if (i >= text.Length || text[i] != '=')
            {
                SkipEntry(text, ref i);
                continue;
            }
            i++;
            SkipSpace(text, ref i);
            if (!TryToken(text, ref i, out var value))
            {
                SkipEntry(text, ref i);
                continue;
            }
            SkipSpace(text, ref i);
            if (i < text.Length && text[i] == ';')
                i++;
            else
                SkipEntry(text, ref i);
            if (key.Length > 0)
                table[key] = value;
        }
        return table;
    }

    private static string Decode(byte[] bytes)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        // No byte order mark: NUL bytes at alternating positions tell UTF-16 from UTF-8 or Latin-1.
        var sample = Math.Min(bytes.Length, 512);
        var evenNul = 0;
        var oddNul = 0;
        for (var i = 0; i < sample; i++)
        {
            if (bytes[i] != 0)
                continue;
            if ((i & 1) == 0)
                evenNul++;
            else
                oddNul++;
        }
        if (sample >= 4 && oddNul > sample / 4 && evenNul == 0)
            return Encoding.Unicode.GetString(bytes);
        if (sample >= 4 && evenNul > sample / 4 && oddNul == 0)
            return Encoding.BigEndianUnicode.GetString(bytes);
        return Encoding.UTF8.GetString(bytes);
    }

    private static void SkipSpace(string text, ref int i)
    {
        while (i < text.Length)
        {
            if (char.IsWhiteSpace(text[i]))
            {
                i++;
                continue;
            }
            if (text[i] == '/' && i + 1 < text.Length && text[i + 1] == '/')
            {
                i += 2;
                while (i < text.Length && text[i] != '\n' && text[i] != '\r')
                    i++;
                continue;
            }
            if (text[i] == '/' && i + 1 < text.Length && text[i + 1] == '*')
            {
                i += 2;
                while (i + 1 < text.Length && !(text[i] == '*' && text[i + 1] == '/'))
                    i++;
                i = Math.Min(text.Length, i + 2);
                continue;
            }
            break;
        }
    }

    private static void SkipEntry(string text, ref int i)
    {
        while (i < text.Length)
        {
            if (text[i] == ';')
            {
                i++;
                return;
            }
            if (text[i] == '"')
            {
                var ignored = i;
                TryQuoted(text, ref ignored, out _);
                if (ignored > i)
                {
                    i = ignored;
                    continue;
                }
            }
            i++;
        }
    }

    private static bool TryToken(string text, ref int i, out string value)
    {
        if (i >= text.Length)
        {
            value = "";
            return false;
        }
        if (text[i] == '"')
            return TryQuoted(text, ref i, out value);
        var start = i;
        while (i < text.Length && text[i] is not ('=' or ';' or '"') && !char.IsWhiteSpace(text[i]) && text[i] != '/')
            i++;
        value = text[start..i];
        return i > start;
    }

    private static bool TryQuoted(string text, ref int i, out string value)
    {
        var sb = new StringBuilder();
        i++;
        while (i < text.Length)
        {
            var c = text[i++];
            if (c == '"')
            {
                value = sb.ToString();
                return true;
            }
            if (c != '\\' || i >= text.Length)
            {
                sb.Append(c);
                continue;
            }
            var escape = text[i++];
            switch (escape)
            {
                case 'n':
                    sb.Append('\n');
                    break;
                case 'r':
                    sb.Append('\r');
                    break;
                case 't':
                    sb.Append('\t');
                    break;
                case 'b':
                    sb.Append('\b');
                    break;
                case 'f':
                    sb.Append('\f');
                    break;
                case 'U' or 'u' when i + 4 <= text.Length && ushort.TryParse(text.AsSpan(i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var code):
                    sb.Append((char)code);
                    i += 4;
                    break;
                case >= '0' and <= '7':
                    {
                        var octal = escape - '0';
                        var digits = 1;
                        while (digits < 3 && i < text.Length && text[i] is >= '0' and <= '7')
                        {
                            octal = octal * 8 + (text[i++] - '0');
                            digits++;
                        }
                        sb.Append((char)octal);
                        break;
                    }
                default:
                    sb.Append(escape);
                    break;
            }
        }
        value = sb.ToString();
        return false;
    }
}
