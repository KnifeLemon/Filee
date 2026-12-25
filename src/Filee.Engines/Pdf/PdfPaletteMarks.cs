// Gives back the palettes PDFsharp misreads. An indexed colour space keeps its colours in a string of bytes. PDFsharp
// takes a string that starts with a byte order mark (FE FF, FF FE or EF BB BF) for text, turns it into characters and
// writes those in UTF-16, so every colour of a palette whose first colour is, say, 255 254 250 came out wrong after any
// change to the PDF, even a rotation.
//
// The file is searched for such palettes before PDFsharp has it; what PDFsharp made of each one is worked out and, where
// an opened document has exactly that, the bytes of the file go back in. Palettes in object streams are not found (the
// colour space of a picture is usually written in the picture's own object, which can't be in one).

using System.Buffers;
using System.Text;
using System.Text.RegularExpressions;
using PdfSharp.Pdf;

namespace Filee.Engines.Pdf;

internal static partial class PdfPaletteMarks
{
    /// <summary>The most bytes from "/Indexed" to the end of its string: 256 colours of 4 parts, each written "\377".</summary>
    private const int MaxLength = 8 * 1024;

    private const int Window = 1024 * 1024;

    /// <summary>Palettes looked at in one file at most, so that a crafted one can't take minutes.</summary>
    private const int MaxPalettes = 20_000;

    /// <summary>Levels of arrays and dictionaries walked; a palette is one or a few levels down in its object.</summary>
    private const int MaxDepth = 16;

    [GeneratedRegex(@"\G/Indexed\s*(?:/[^\s/\[\]<>()]+|\d+\s+\d+\s+R|\[[^\[\]]*(?:\[[^\[\]]*\][^\[\]]*)*\])\s*\d+\s*(?:<(?<hex>[0-9A-Fa-f\s]+)>|\((?<text>(?:\\.|[^\\()]|(?<open>\()|(?<-open>\)))*)(?(open)(?!))\))", RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex Palette();

    /// <summary>The palettes of the PDF that start with a byte order mark, by what PDFsharp reads them as; empty for nearly every file.</summary>
    public static IReadOnlyDictionary<string, string> Find(Stream pdf, CancellationToken cancellationToken)
    {
        var found = new Dictionary<string, string>(StringComparer.Ordinal);
        var buffer = ArrayPool<byte>.Shared.Rent(Window + MaxLength);
        try
        {
            var (kept, seen) = (0, 0);
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var read = pdf.ReadAtLeast(buffer.AsSpan(kept, Window + MaxLength - kept), Window + MaxLength - kept, throwOnEndOfStream: false);
                var length = kept + read;
                var last = length < Window + MaxLength;
                // What starts in the last part is looked at with the next window, where the whole of it is.
                var end = last ? length : Window;
                for (var at = 0; at < end;)
                {
                    var next = buffer.AsSpan(at, length - at).IndexOf("/Indexed"u8);
                    if (next < 0 || at + next >= end)
                        break;
                    at += next;
                    if (++seen > MaxPalettes)
                        return found;
                    if (Palette().Match(Encoding.Latin1.GetString(buffer, at, Math.Min(MaxLength, length - at))) is { Success: true } match)
                    {
                        var bytes = match.Groups["hex"] is { Success: true } hex ? Hex(hex.Value) : Literal(match.Groups["text"].Value);
                        if (Misread(bytes) is { } misread)
                            found.TryAdd(misread, bytes);
                    }
                    at += "/Indexed".Length;
                }
                if (last)
                    return found;
                kept = length - Window;
                buffer.AsSpan(Window, kept).CopyTo(buffer);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <summary>Puts the bytes of the file back into the palettes of the document opened from it.</summary>
    public static void Restore(PdfDocument document, IReadOnlyDictionary<string, string> palettes)
    {
        if (palettes.Count == 0)
            return;
        foreach (var item in document.Internals.GetAllObjects())
            Walk(item, 0);

        void Walk(PdfItem? item, int depth)
        {
            if (depth > MaxDepth)
                return;
            if (item is PdfArray array)
            {
                if (array.Elements.Count == 4 && array.Elements[0] is PdfName { Value: "/Indexed" })
                {
                    if (array.Elements[3] is PdfString { Encoding: PdfStringEncoding.Unicode } text && palettes.TryGetValue(text.Value, out var bytes))
                        array.Elements[3] = new PdfString(bytes, PdfStringEncoding.RawEncoding);
                    return;
                }
                foreach (var element in array.Elements)
                    Walk(element, depth + 1);
            }
            else if (item is PdfDictionary dictionary)
            {
                foreach (var element in dictionary.Elements.Values)
                    Walk(element, depth + 1);
            }
        }
    }

    /// <summary>What PDFsharp reads a string of these bytes as; null when it keeps the bytes.</summary>
    private static string? Misread(string bytes)
    {
        if (bytes.StartsWith("\u00fe\u00ff", StringComparison.Ordinal))
            return Characters(0);
        if (bytes.StartsWith("\u00ff\u00fe", StringComparison.Ordinal))
            return Characters(1);
        if (bytes.StartsWith("\u00ef\u00bb\u00bf", StringComparison.Ordinal))
            return Encoding.UTF8.GetString(Encoding.Latin1.GetBytes(bytes[3..]));
        return null;

        // Two bytes a character, also where that is half a pair (Encoding would replace it); an odd number of bytes gets
        // a "0" more, the character.
        string Characters(int high)
        {
            var whole = bytes.Length % 2 == 0 ? bytes : bytes + '0';
            return string.Create(whole.Length / 2 - 1, (whole, high), static (text, from) =>
            {
                for (var i = 0; i < text.Length; i++)
                    text[i] = (char)(from.whole[2 * i + 2 + from.high] << 8 | from.whole[2 * i + 3 - from.high]);
            });
        }
    }

    private static string Hex(string digits)
    {
        var hex = string.Concat(digits.Where(char.IsAsciiHexDigit));
        return Encoding.Latin1.GetString(Convert.FromHexString(hex.Length % 2 == 0 ? hex : hex + "0"));
    }

    /// <summary>The bytes of a string in parentheses: escapes, octal codes and line ends as PDF has them (ISO 32000-1, 7.3.4.2).</summary>
    private static string Literal(string text)
    {
        var bytes = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '\r')
            {
                bytes.Append('\n');
                if (i + 1 < text.Length && text[i + 1] == '\n')
                    i++;
            }
            else if (c != '\\' || i + 1 == text.Length)
            {
                bytes.Append(c);
            }
            else if (text[++i] is >= '0' and <= '7')
            {
                var value = text[i] - '0';
                for (var more = 0; more < 2 && i + 1 < text.Length && text[i + 1] is >= '0' and <= '7'; more++)
                    value = value * 8 + text[++i] - '0';
                bytes.Append((char)(value & 0xFF));
            }
            else if (text[i] == '\r')
            {
                if (i + 1 < text.Length && text[i + 1] == '\n')
                    i++;
            }
            else if (text[i] != '\n')
            {
                bytes.Append(text[i] switch { 'n' => '\n', 'r' => '\r', 't' => '\t', 'b' => '\b', 'f' => '\f', var other => other });
            }
        }
        return bytes.ToString();
    }
}
