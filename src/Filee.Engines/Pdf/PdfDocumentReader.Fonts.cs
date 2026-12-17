// Whether a font is as bold and italic as its name says. A PDF names a style after a comma ("MicrosoftYaHei,Italic"),
// and some programs (TCPDF) do so for a style they asked for while the font they embed is the plain one: the page shows
// upright text, and the Word document came out slanted (issue #1311). The embedded TrueType file itself knows: the
// macStyle of its "head" table. A style the program draws by itself still counts: slanted letters, outlined bold.

using System.Buffers.Binary;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Filters;
using UglyToad.PdfPig.Tokens;

namespace Filee.Engines.Pdf;

internal sealed partial class PdfDocumentReader
{
    /// <summary>The PDF being read, for the fonts' files.</summary>
    private PdfDocument? _pdf;

    /// <summary>By font name: the style of the embedded file, null when the name is to be believed.</summary>
    private readonly Dictionary<string, (bool Bold, bool Italic)?> _embeddedStyles = new(StringComparer.Ordinal);

    /// <summary>Looks up the embedded files of the page's fonts with a style after a comma.</summary>
    private void NoteEmbeddedStyles(Page page)
    {
        if (_pdf is not { } pdf)
            return;
        try
        {
            // A page without fonts of its own inherits them, which PdfPig has resolved by now.
            if (Follow(pdf, page.Dictionary, "Resources") is not { } resources || Follow(pdf, resources, "Font") is not { } fonts)
                return;
            foreach (var entry in fonts.Data.Values)
            {
                if (AsDictionary(pdf, entry) is not { } font || Value(pdf, font, "BaseFont") is not NameToken { Data: var name }
                    || !name.Contains(',') || _embeddedStyles.ContainsKey(name))
                    continue;
                var descendant = Value(pdf, font, "DescendantFonts") is ArrayToken { Data: [var first, ..] } ? AsDictionary(pdf, first) : font;
                _embeddedStyles[name] = descendant is not null && Follow(pdf, descendant, "FontDescriptor") is { } descriptor
                    && Value(pdf, descriptor, "FontFile2") is StreamToken file
                        ? MacStyle(file.Decode(pdf.Structure.FilterProvider, pdf.Structure.TokenScanner).Span)
                        : null;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // A damaged font: its name decides.
        }
    }

    /// <summary>Bold and italic of a TrueType file's "head" table; null when it has none.</summary>
    internal static (bool Bold, bool Italic)? MacStyle(ReadOnlySpan<byte> font)
    {
        if (font.Length < 12)
            return null;
        var tables = BinaryPrimitives.ReadUInt16BigEndian(font[4..]);
        for (var t = 0; t < tables && 12 + (t + 1) * 16 <= font.Length; t++)
        {
            var record = font.Slice(12 + t * 16, 16);
            if (!record[..4].SequenceEqual("head"u8))
                continue;
            var offset = BinaryPrimitives.ReadUInt32BigEndian(record[8..]);
            if (offset + 46L > font.Length)
                return null;
            var style = BinaryPrimitives.ReadUInt16BigEndian(font[((int)offset + 44)..]);
            return ((style & 1) != 0, (style & 2) != 0);
        }
        return null;
    }

    /// <summary>Whether the letter itself is drawn slanted.</summary>
    private static bool IsSlanted(Letter letter)
    {
        var box = letter.GlyphRectangle;
        var height = box.TopLeft.Y - box.BottomLeft.Y;
        return height > 0 && Math.Abs(box.TopLeft.X - box.BottomLeft.X) > 0.1 * height;
    }

    private static DictionaryToken? Follow(PdfDocument pdf, DictionaryToken dictionary, string key) => AsDictionary(pdf, Value(pdf, dictionary, key));

    private static DictionaryToken? AsDictionary(PdfDocument pdf, IToken? token) => Resolved(pdf, token) as DictionaryToken;

    private static IToken? Value(PdfDocument pdf, DictionaryToken dictionary, string key) =>
        dictionary.Data.TryGetValue(key, out var value) ? Resolved(pdf, value) : null;

    private static IToken? Resolved(PdfDocument pdf, IToken? token)
    {
        for (var hops = 0; token is IndirectReferenceToken reference && hops < 8; hops++)
            token = pdf.Structure.GetObject(reference.Data)?.Data;
        return token is IndirectReferenceToken ? null : token;
    }
}
