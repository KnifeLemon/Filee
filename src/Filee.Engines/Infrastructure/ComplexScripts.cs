// Scripts whose text needs complex shaping: letters that join (Arabic), right-to-left order (Arabic, Hebrew), vowel
// signs drawn before the consonant they follow, conjuncts and stacked marks (the Indic scripts, Thai, Khmer, Myanmar,
// Tibetan, ...). The PDF reader puts the characters of such text back in their logical order
// (PdfDocumentReader.ComplexText), and the DOCX writer marks right-to-left runs.

using System.Text;

namespace Filee.Engines.Infrastructure;

/// <summary>Tells text in scripts that need complex shaping, and the direction of a text.</summary>
internal static class ComplexScripts
{
    /// <summary>Unicode blocks of scripts that need shaping, by first code point.</summary>
    private static readonly (int Start, int End)[] Blocks =
    [
        (0x0590, 0x05FF), // Hebrew
        (0x0600, 0x06FF), // Arabic
        (0x0700, 0x074F), // Syriac
        (0x0750, 0x077F), // Arabic
        (0x0780, 0x07BF), // Thaana
        (0x07C0, 0x07FF), // N'Ko
        (0x0800, 0x083F), // Samaritan
        (0x0840, 0x085F), // Mandaic
        (0x0860, 0x086F), // Syriac
        (0x0870, 0x08FF), // Arabic
        (0x0900, 0x097F), // Devanagari
        (0x0980, 0x09FF), // Bengali
        (0x0A00, 0x0A7F), // Gurmukhi
        (0x0A80, 0x0AFF), // Gujarati
        (0x0B00, 0x0B7F), // Odia
        (0x0B80, 0x0BFF), // Tamil
        (0x0C00, 0x0C7F), // Telugu
        (0x0C80, 0x0CFF), // Kannada
        (0x0D00, 0x0D7F), // Malayalam
        (0x0D80, 0x0DFF), // Sinhala
        (0x0E00, 0x0E7F), // Thai
        (0x0E80, 0x0EFF), // Lao
        (0x0F00, 0x0FFF), // Tibetan
        (0x1000, 0x109F), // Myanmar
        (0x1780, 0x17FF), // Khmer
        (0x1800, 0x18AF), // Mongolian
        (0x1900, 0x194F), // Limbu
        (0x1950, 0x19DF), // Tai Le
        (0x19E0, 0x19FF), // Khmer
        (0x1A00, 0x1A1F), // Buginese
        (0x1A20, 0x1AAF), // Tai Tham
        (0x1B00, 0x1B7F), // Balinese
        (0x1B80, 0x1BBF), // Sundanese
        (0x1BC0, 0x1BFF), // Batak
        (0x1C00, 0x1C4F), // Lepcha
        (0xA800, 0xA82F), // Syloti Nagri
        (0xA880, 0xA8DF), // Saurashtra
        (0xA8E0, 0xA8FF), // Devanagari
        (0xA900, 0xA95F), // Kayah Li
        (0xA980, 0xA9DF), // Javanese
        (0xA9E0, 0xA9FF), // Myanmar
        (0xAA00, 0xAA5F), // Cham
        (0xAA60, 0xAA7F), // Myanmar
        (0xAA80, 0xAADF), // Tai Viet
        (0xAAE0, 0xAAFF), // Meetei Mayek
        (0xABC0, 0xABFF), // Meetei Mayek
        (0xFB1D, 0xFB4F), // Hebrew
        (0xFB50, 0xFDFF), // Arabic
        (0xFE70, 0xFEFF), // Arabic
        (0x10800, 0x10FFF), // right-to-left
        (0x11000, 0x11FFF), // Brahmic
    ];

    private static bool IsComplex(int codePoint)
    {
        // Latin, Greek, Cyrillic, Armenian; CJK, Hangul and punctuation in between: the common case, answered at once.
        if (codePoint < 0x0590 || codePoint is >= 0x2000 and < 0xA800 or >= 0xAC00 and < 0xFB1D)
            return false;
        foreach (var (start, end) in Blocks)
        {
            if (codePoint < start)
                return false;
            if (codePoint <= end)
                return true;
        }
        return false;
    }

    /// <summary>A letter of a right-to-left script (Hebrew, Arabic, Syriac, Thaana, N'Ko, ...).</summary>
    private static bool IsRightToLeft(int codePoint) =>
        codePoint is >= 0x0590 and <= 0x08FF or >= 0xFB1D and <= 0xFDFF or >= 0xFE70 and <= 0xFEFF
            or >= 0x10800 and <= 0x10FFF or >= 0x1E800 and <= 0x1EFFF;

    /// <summary>
    /// The direction of <paramref name="text"/> by its letters: -1 when it has right-to-left letters and at least as many
    /// of them as left-to-right ones, 1 when it has left-to-right letters or digits only, 0 without either.
    /// </summary>
    public static int Direction(string text)
    {
        int rtl = 0, ltr = 0, digits = 0;
        for (var i = 0; i < text.Length; i++)
        {
            int codePoint = text[i];
            if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                codePoint = char.ConvertToUtf32(text[i], text[++i]);
            if (IsRightToLeft(codePoint))
            {
                // Arabic-Indic digits are numbers: they keep their left-to-right order within the right-to-left text.
                if (codePoint is >= 0x0660 and <= 0x0669 or >= 0x06F0 and <= 0x06F9)
                    digits++;
                else if (Rune.IsLetter(new Rune(codePoint)))
                    rtl++;
            }
            else if (Rune.IsLetter(new Rune(codePoint)))
            {
                ltr++;
            }
            else if (Rune.IsDigit(new Rune(codePoint)))
            {
                digits++;
            }
        }
        return rtl > 0 && rtl >= ltr ? -1 : ltr + digits > 0 ? 1 : 0;
    }

    /// <summary>True if <paramref name="text"/> has a character of a script that needs shaping.</summary>
    public static bool Contains(string text)
    {
        foreach (var rune in text.EnumerateRunes())
            if (IsComplex(rune.Value))
                return true;
        return false;
    }
}
