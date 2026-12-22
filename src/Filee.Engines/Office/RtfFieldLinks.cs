// The field instructions of an RTF, read the way an RTF reader does: groups, control words, \'hh and \uN characters and
// \bin data. A plain search for a field name misses one that is written in pieces or behind another control word.
//
// A field stays when its type is one of the known ones that show something of the document itself. Every other
// instruction is replaced by a field name no program knows, so the field's last result stays as text. That takes out
// INCLUDEPICTURE, INCLUDETEXT, LINK and DDE in whatever spelling, and anything this reader doesn't understand.

using System.Globalization;
using System.Text;

namespace Filee.Engines.Office;

internal static class RtfFieldLinks
{
    internal const string Removed = "FILEEREMOVED";

    /// <summary>Longest control word RTF readers take: the letters after it are text to some of them.</summary>
    private const int MaxControlWord = 32;

    /// <summary>Field types that read nothing outside the document. A formula starts with "=".</summary>
    private static readonly HashSet<string> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        "ADDIN", "ADDRESSBLOCK", "ADVANCE", "ASK", "AUTHOR", "AUTONUM", "AUTONUMLGL", "AUTONUMOUT", "AUTOTEXT", "AUTOTEXTLIST",
        "BARCODE", "BIBLIOGRAPHY", "BIDIOUTLINE", "CITATION", "COMMENTS", "COMPARE", "CONTROL", "CREATEDATE", "DATE", "DISPLAYBARCODE",
        "DOCPROPERTY", "DOCVARIABLE", "EDITTIME", "EMBED", "EQ", "FILENAME", "FILESIZE", "FILLIN", "FORMCHECKBOX", "FORMDROPDOWN",
        "FORMTEXT", "GOTOBUTTON", "GREETINGLINE", "HTMLCONTROL", "HYPERLINK", "IF", "INDEX", "INFO", "KEYWORDS", "LASTSAVEDBY",
        "LISTNUM", "MACROBUTTON", "MERGEBARCODE", "MERGEFIELD", "MERGEREC", "MERGESEQ", "NEXT", "NEXTIF", "NOTEREF", "NUMCHARS",
        "NUMPAGES", "NUMWORDS", "PAGE", "PAGEREF", "PRINT", "PRINTDATE", "PRIVATE", "QUOTE", "REF", "REVNUM", "SAVEDATE", "SECTION",
        "SECTIONPAGES", "SEQ", "SET", "SHAPE", "SKIPIF", "STYLEREF", "SUBJECT", "SYMBOL", "TA", "TC", "TEMPLATE", "TIME", "TITLE",
        "TOA", "TOC", "USERADDRESS", "USERINITIALS", "USERNAME", "XE",
    };

    private static readonly string[] Links = ["INCLUDEPICTURE", "INCLUDETEXT", "DDEAUTO"];

    /// <summary>The RTF (Latin-1 text) without fields that read from outside the document, or null when it has none.</summary>
    public static string? Strip(string rtf)
    {
        var output = new StringBuilder();
        var copied = 0;
        void Replace(int start, int end, string with)
        {
            output.Append(rtf, copied, start - copied).Append(with);
            copied = end;
        }

        for (var at = 0; at < rtf.Length;)
        {
            var token = Read(rtf, at);
            if (token.Kind == Kind.Word && token.Word.Equals("fldinst", StringComparison.OrdinalIgnoreCase))
            {
                var end = EndOfGroup(rtf, token.End);
                if (!StaysInside(rtf, token.End, end))
                {
                    Replace(token.End, end, $" {Removed} ");
                    at = end;
                    continue;
                }
            }
            // Word's own marks for the start, middle and end of a field: in an RTF's text they'd make one without \field.
            else if (token.Kind is Kind.Character or Kind.Unicode && token.Value is >= 0x13 and <= 0x15)
            {
                Replace(token.Start, token.End, " ");
            }
            at = token.End;
        }
        return copied == 0 ? null : output.Append(rtf, copied, rtf.Length - copied).ToString();
    }

    /// <summary>Whether the instruction between the two places is a field that reads nothing from outside.</summary>
    private static bool StaysInside(string rtf, int start, int end)
    {
        // Readers differ in what they skip: groups marked \* they don't know, and the characters that stand in for a \uN
        // one. The instruction has to be harmless both ways.
        var all = new StringBuilder();
        var shown = new StringBuilder();
        var depth = 0;
        var hiddenFrom = int.MaxValue;
        var fallbacks = new Stack<int>();
        var fallback = 1;
        var skip = 0;
        for (var at = start; at < end;)
        {
            var token = Read(rtf, at);
            at = token.End;
            switch (token.Kind)
            {
                case Kind.Open:
                    depth++;
                    fallbacks.Push(fallback);
                    skip = 0;
                    break;
                case Kind.Close:
                    if (depth == hiddenFrom)
                        hiddenFrom = int.MaxValue;
                    depth--;
                    fallback = fallbacks.TryPop(out var outer) ? outer : 1;
                    skip = 0;
                    break;
                case Kind.Ignorable:
                    hiddenFrom = Math.Min(hiddenFrom, depth);
                    break;
                case Kind.Word when token.Word.Length > MaxControlWord:
                    return false;
                case Kind.Word:
                    if (token.Word == "uc")
                        fallback = Math.Max(0, token.Value);
                    break;
                case Kind.Unicode:
                    Add((char)token.Value, shownToo: true);
                    skip = fallback;
                    break;
                case Kind.Character:
                    Add((char)token.Value, shownToo: skip == 0);
                    skip = Math.Max(0, skip - 1);
                    break;
            }
        }
        return Harmless(all.ToString()) && Harmless(shown.ToString());

        void Add(char character, bool shownToo)
        {
            all.Append(character);
            if (shownToo && depth < hiddenFrom)
                shown.Append(character);
        }
    }

    private static bool Harmless(string instruction)
    {
        if (Links.Any(link => instruction.Contains(link, StringComparison.OrdinalIgnoreCase)))
            return false;
        var text = instruction.AsSpan().TrimStart();
        if (text.IsEmpty || text[0] == '=')
            return true;
        var length = 0;
        while (length < text.Length && char.IsLetterOrDigit(text[length]))
            length++;
        return Known.Contains(text[..length].ToString());
    }

    /// <summary>Where the group that is open at <paramref name="at"/> closes: its brace, or the end of the text.</summary>
    private static int EndOfGroup(string rtf, int at)
    {
        for (var depth = 0; at < rtf.Length;)
        {
            var token = Read(rtf, at);
            if (token.Kind == Kind.Open)
                depth++;
            else if (token.Kind == Kind.Close && depth-- == 0)
                return token.Start;
            at = token.End;
        }
        return rtf.Length;
    }

    private enum Kind { Open, Close, Word, Ignorable, Character, Unicode, Nothing }

    /// <param name="Word">A control word's letters.</param>
    /// <param name="Value">A control word's number (0 without one), or a character's code.</param>
    private readonly record struct Token(Kind Kind, int Start, int End, string Word = "", int Value = 0);

    private static Token Read(string rtf, int at)
    {
        var first = rtf[at];
        if (first == '{')
            return new(Kind.Open, at, at + 1);
        if (first == '}')
            return new(Kind.Close, at, at + 1);
        if (first is '\r' or '\n')
            return new(Kind.Nothing, at, at + 1);
        if (first != '\\' || at + 1 >= rtf.Length)
            return new(Kind.Character, at, at + 1, Value: first);

        var next = rtf[at + 1];
        if (next == '\'')
            return at + 4 <= rtf.Length && byte.TryParse(rtf.AsSpan(at + 2, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var code)
                ? new(Kind.Character, at, at + 4, Value: code)
                : new(Kind.Nothing, at, at + 2);
        if (next == '*')
            return new(Kind.Ignorable, at, at + 2);
        if (!char.IsAsciiLetter(next))
            return next is '\\' or '{' or '}' ? new(Kind.Character, at, at + 2, Value: next) : new(Kind.Nothing, at, at + 2);

        var end = at + 1;
        while (end < rtf.Length && char.IsAsciiLetter(rtf[end]))
            end++;
        var word = rtf[(at + 1)..end];
        var digits = end;
        if (end < rtf.Length && rtf[end] == '-')
            end++;
        while (end < rtf.Length && char.IsAsciiDigit(rtf[end]))
            end++;
        if (!int.TryParse(rtf.AsSpan(digits, end - digits), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value) && end == digits + 1
            && rtf[digits] == '-')
            end = digits; // a "-" without a number is text
        if (end < rtf.Length && rtf[end] == ' ')
            end++;
        if (word == "bin" && value > 0)
            return new(Kind.Nothing, at, (int)Math.Min((long)end + value, rtf.Length));
        return word == "u" ? new(Kind.Unicode, at, end, Value: value & 0xFFFF) : new(Kind.Word, at, end, word, value);
    }
}
