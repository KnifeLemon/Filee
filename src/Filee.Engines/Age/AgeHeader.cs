// Parsing and writing of the age v1 textual header and its optional ASCII armor (age-encryption.org/v1).

using System.Security.Cryptography;
using System.Text;

namespace Filee.Engines.Age;

internal sealed record AgeStanza(string Type, IReadOnlyList<string> Args, byte[] Body);

internal sealed class AgeHeader
{
    public const string Intro = "age-encryption.org/v1\n";
    public const string ArmorBegin = "-----BEGIN AGE ENCRYPTED FILE-----";
    public const string ArmorEnd = "-----END AGE ENCRYPTED FILE-----";
    private const int ColumnsPerLine = 64;
    private const int BytesPerLine = ColumnsPerLine / 4 * 3;
    internal const int MaxHeaderBytes = 2 << 20;
    private const int MaxStanzas = 1024;
    private const int MaxArgs = 128;

    public required IReadOnlyList<AgeStanza> Stanzas { get; init; }
    public required byte[] Mac { get; init; }

    /// <summary>Bytes of the header up to (not including) the space after "---", used for the HMAC.</summary>
    public required byte[] MacInput { get; init; }

    public static byte[] HeaderMacKey(ReadOnlySpan<byte> fileKey) =>
        AgePrimitives.HkdfSha256(fileKey, [], "header"u8, 32);

    public bool VerifyMac(ReadOnlySpan<byte> fileKey)
    {
        var expected = HMACSHA256.HashData(HeaderMacKey(fileKey), MacInput);
        return CryptographicOperations.FixedTimeEquals(expected, Mac);
    }

    /// <summary>Writes a complete header with the MAC computed from <paramref name="fileKey"/>.</summary>
    public static (byte[] Header, byte[] MacInput) Write(IReadOnlyList<AgeStanza> stanzas, ReadOnlySpan<byte> fileKey)
    {
        if (stanzas.Count == 0 || stanzas.Count > MaxStanzas)
            throw new InvalidDataException("Invalid number of recipient stanzas.");
        var buffer = new MemoryStream();
        using (var writer = new StreamWriter(buffer, new UTF8Encoding(false), leaveOpen: true) { NewLine = "\n" })
        {
            writer.Write(Intro);
            foreach (var stanza in stanzas)
            {
                WriteStanza(writer, stanza);
            }
            writer.Write("---");
        }
        var macInput = buffer.ToArray();
        var mac = HMACSHA256.HashData(HeaderMacKey(fileKey), macInput);
        var header = new byte[macInput.Length + 1 + AgePrimitives.Base64(mac).Length + 1];
        macInput.CopyTo(header, 0);
        header[macInput.Length] = (byte)' ';
        Encoding.ASCII.GetBytes(AgePrimitives.Base64(mac) + "\n").CopyTo(header.AsSpan(macInput.Length + 1));
        return (header, macInput);
    }

    private static void WriteStanza(StreamWriter writer, AgeStanza stanza)
    {
        if (!IsValidString(stanza.Type) || stanza.Args.Count > MaxArgs || stanza.Args.Any(a => !IsValidString(a)))
            throw new InvalidDataException("Invalid recipient stanza.");
        writer.Write("-> ");
        writer.Write(stanza.Type);
        foreach (var arg in stanza.Args)
        {
            writer.Write(' ');
            writer.Write(arg);
        }
        writer.Write('\n');
        var body = AgePrimitives.Base64(stanza.Body);
        for (var i = 0; i < body.Length; i += ColumnsPerLine)
            writer.WriteLine(body[i..Math.Min(i + ColumnsPerLine, body.Length)]);
        if (body.Length % ColumnsPerLine == 0)
            writer.Write('\n');
    }

    /// <summary>Parses the header from the start of <paramref name="data"/> and returns the number of bytes it occupied.</summary>
    public static bool TryParse(ReadOnlySpan<byte> data, out AgeHeader? header, out int consumed, out AgeFailure failure,
        CancellationToken cancellationToken = default)
    {
        header = null;
        consumed = 0;
        failure = AgeFailure.HeaderFailure;
        if (data.Length < Intro.Length || !data[..Intro.Length].SequenceEqual("age-encryption.org/v1\n"u8))
            return false;
        var position = Intro.Length;
        var stanzas = new List<AgeStanza>();
        var macInputEnd = -1;
        byte[]? mac = null;
        while (position < data.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!TryReadLine(data, ref position, out var line) || line.Length == 0 || !IsValidLine(line))
                return false;
            if (position > MaxHeaderBytes)
                return false;
            if (line.StartsWith("---"u8))
            {
                var text = Encoding.ASCII.GetString(line);
                var parts = SplitArgs(text);
                if (parts is not ["---", var encoded] || encoded.Length == 0
                    || !AgePrimitives.TryBase64(encoded, out var macBytes) || macBytes.Length != 32)
                    return false;
                mac = macBytes;
                macInputEnd = position - line.Length - 1 + 3; // include the "---" mark, exclude the space after it
                break;
            }
            if (stanzas.Count == MaxStanzas)
                return false;
            if (!line.StartsWith("->"u8))
                return false;
            var opening = SplitArgs(Encoding.ASCII.GetString(line));
            if (opening is not ["->", var type, ..] || opening.Count - 2 > MaxArgs
                || opening.Skip(1).Any(a => !IsValidString(a)))
                return false;
            var body = new MemoryStream();
            while (true)
            {
                if (!TryReadLine(data, ref position, out var bodyLine))
                    return false;
                if (position > MaxHeaderBytes)
                    return false;
                if (!AgePrimitives.TryBase64(Encoding.ASCII.GetString(bodyLine), out var decoded))
                    return false;
                if (decoded.Length > BytesPerLine)
                    return false;
                body.Write(decoded);
                if (decoded.Length < BytesPerLine)
                    break;
            }
            stanzas.Add(new AgeStanza(type, opening.Skip(2).ToArray(), body.ToArray()));
        }
        if (mac is null || macInputEnd < 0 || stanzas.Count == 0)
            return false;
        header = new AgeHeader { Stanzas = stanzas, Mac = mac, MacInput = data[..macInputEnd].ToArray() };
        consumed = position;
        failure = AgeFailure.Ok;
        return true;
    }

    private static bool TryReadLine(ReadOnlySpan<byte> data, ref int position, out ReadOnlySpan<byte> line)
    {
        var end = data[position..].IndexOf((byte)'\n');
        if (end < 0)
        {
            line = [];
            return false;
        }
        line = data.Slice(position, end);
        position += end + 1;
        return true;
    }

    private static List<string> SplitArgs(string line)
    {
        var space = line.IndexOf(' ');
        if (space < 0)
            return [line];
        var rest = line[(space + 1)..];
        return [line[..space], .. rest.Split(' ')];
    }

    private static bool IsValidString(string text) =>
        text.Length > 0 && text.All(c => c is >= (char)33 and <= (char)126);

    private static bool IsValidLine(ReadOnlySpan<byte> line)
    {
        foreach (var b in line)
        {
            if (b < 32 || b > 126)
                return false;
        }
        return true;
    }

    /// <summary>Decodes ASCII armor (strict PEM without headers, 64-column base64), returning the binary age file.</summary>
    public static bool TryDearmor(ReadOnlySpan<byte> data, out byte[] binary)
    {
        binary = [];
        const int MaxWhitespace = 1024;
        var text = Encoding.ASCII.GetString(data);
        var lines = text.Replace("\r\n", "\n").Split('\n');
        var index = 0;
        var removedWhitespace = 0;
        while (index < lines.Length && string.IsNullOrWhiteSpace(lines[index]))
        {
            removedWhitespace += lines[index].Length + 1;
            if (removedWhitespace > MaxWhitespace)
                return false;
            index++;
        }
        if (index >= lines.Length || lines[index] != ArmorBegin)
            return false;
        index++;
        var result = new MemoryStream();
        var sawFinal = false;
        while (index < lines.Length)
        {
            var line = lines[index++];
            if (line == ArmorEnd)
            {
                sawFinal = true;
                break;
            }
            if (line.Length == 0 || line.Length > ColumnsPerLine || line.Contains('\r'))
                return false;
            var padded = line + new string('=', (4 - line.Length % 4) % 4);
            try
            {
                var block = Convert.FromBase64String(padded);
                if (Convert.ToBase64String(block) != line)
                    return false;
                result.Write(block);
                if (block.Length < BytesPerLine)
                {
                    if (index >= lines.Length || lines[index] != ArmorEnd)
                        return false;
                    index++;
                    sawFinal = true;
                    break;
                }
            }
            catch (FormatException)
            {
                return false;
            }
        }
        if (!sawFinal)
            return false;
        // At most 1024 bytes of whitespace may follow the footer; anything else is trailing data.
        var trailing = string.Join("\n", lines[index..]);
        if (trailing.Length > MaxWhitespace || !string.IsNullOrWhiteSpace(trailing))
            return false;
        binary = result.ToArray();
        return true;
    }

    /// <summary>Encodes a binary age file in age's ASCII armor.</summary>
    public static byte[] Armor(ReadOnlySpan<byte> binary)
    {
        var body = Convert.ToBase64String(binary);
        var text = new StringBuilder(ArmorBegin.Length + body.Length + body.Length / ColumnsPerLine + ArmorEnd.Length + 4);
        text.Append(ArmorBegin).Append('\n');
        for (var i = 0; i < body.Length; i += ColumnsPerLine)
            text.Append(body, i, Math.Min(ColumnsPerLine, body.Length - i)).Append('\n');
        if (body.Length % ColumnsPerLine == 0)
            text.Append('\n');
        text.Append(ArmorEnd).Append('\n');
        return Encoding.ASCII.GetBytes(text.ToString());
    }
}

internal enum AgeFailure
{
    Ok,
    ArmorFailure,
    HeaderFailure,
    NoMatch,
    HmacFailure,
    PayloadFailure,
}
