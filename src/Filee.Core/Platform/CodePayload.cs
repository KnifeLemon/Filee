// Turns a barcode's payload into text shared by Apple Vision and ZXing.Net: ECI-aware text where the decoder gives one,
// otherwise strict UTF-8, then Latin-1 for legacy byte-mode codes, and hex for binary payloads.

using System.Text;

namespace Filee.Core.Platform;

/// <summary>Decodes the bytes or text a barcode reader found into what the app shows and copies.</summary>
public static class CodePayload
{
    /// <summary>
    /// Picks displayable text from <paramref name="decodedText"/> (which may already honour an ECI designator) and
    /// <paramref name="raw"/>. The returned <c>IsBinary</c> is true when <c>Text</c> holds hex digits instead of text.
    /// </summary>
    public static (string Text, bool IsBinary) Decode(string? decodedText, byte[]? raw)
    {
        var text = decodedText?.TrimEnd('\r', '\n') ?? "";
        if (text.Length > 0 && !IsBinary(text))
            return (text, false);
        if (raw is { Length: > 0 })
        {
            var (plain, binary) = TextOf(raw);
            return binary ? (Convert.ToHexString(raw), true) : (plain, false);
        }
        return text.Length > 0 && !IsBinary(text) ? (text, false) : ("", false);
    }

    /// <summary>Strict UTF-8 first, Latin-1 second; binary when neither is printable text.</summary>
    private static (string Text, bool Binary) TextOf(byte[] raw)
    {
        try
        {
            var utf8 = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(raw);
            if (!IsBinary(utf8))
                return (utf8, false);
        }
        catch (DecoderFallbackException)
        {
        }
        var latin1 = Encoding.Latin1.GetString(raw);
        return !IsBinary(latin1) ? (latin1, false) : ("", true);
    }

    private static bool IsBinary(string text) =>
        text.Contains('\uFFFD') || text.Any(c => char.IsControl(c) && c is not ('\t' or '\r' or '\n'));
}
