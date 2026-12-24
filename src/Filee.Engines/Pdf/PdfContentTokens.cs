// The operators of a PDF content stream, in order, with their operands and where they are in the bytes: what
// PdfContentRounding copies or shortens (PdfContentLexer reads the values instead). Strings, hex strings, dictionaries and arrays are skipped as
// a whole (a "Tj" inside a string is no operator), comments are skipped, and an inline image (BI … ID … EI) is one
// operator, "BI", that ends after its "EI".

using System.Globalization;
using System.Text;

namespace Filee.Engines.Pdf;

internal static class PdfContentTokens
{
    /// <summary>An operand: its bytes, and its value when it is a number or a name ("/F1").</summary>
    internal readonly record struct Operand(int Start, int End, double? Number, string? Name);

    /// <summary>
    /// An operator as <see cref="Walk"/> passes it: reused for the next one, so read it before returning.
    /// <see cref="From"/> is where its operands start (or the operator itself without operands), <see cref="End"/>
    /// where it ends (after "EI" for an inline image).
    /// </summary>
    internal sealed class Operator
    {
        public string Name { get; internal set; } = "";
        public List<Operand> Operands { get; } = [];
        public int From { get; internal set; }
        public int Start { get; internal set; }
        public int End { get; internal set; }

        /// <summary>For "BI": the inline image is an image mask (/IM true or /ImageMask true).</summary>
        public bool InlineMask { get; internal set; }

        /// <summary>The operands' last name ("/Im1" for "/Im1 Do").</summary>
        public string? LastName => Operands.Count > 0 ? Operands[^1].Name : null;

        /// <summary>The last <paramref name="count"/> operands as numbers, or null when they aren't all numbers.</summary>
        public double[]? Numbers(int count)
        {
            if (Operands.Count < count)
                return null;
            var numbers = new double[count];
            for (var k = 0; k < count; k++)
            {
                if (Operands[Operands.Count - count + k].Number is not { } number)
                    return null;
                numbers[k] = number;
            }
            return numbers;
        }
    }

    /// <summary>Calls <paramref name="visit"/> for each operator of <paramref name="data"/>, in order.</summary>
    public static void Walk(byte[] data, Action<Operator> visit)
    {
        var op = new Operator();
        var operands = -1; // where the operands of the coming operator start
        var i = 0;
        while (i < data.Length)
        {
            var c = data[i];
            if (IsWhite(c))
            {
                i++;
                continue;
            }
            if (c == '%')
            {
                while (i < data.Length && data[i] is not ((byte)'\r' or (byte)'\n'))
                    i++;
                continue;
            }

            var start = i;
            var isOperand = true;
            double? number = null;
            string? name = null;
            switch (c)
            {
                case (byte)'(':
                    i = SkipString(data, i);
                    break;
                case (byte)'<':
                    i = i + 1 < data.Length && data[i + 1] == '<' ? SkipDictionary(data, i) : SkipHex(data, i);
                    break;
                case (byte)'[' or (byte)']' or (byte)'{' or (byte)'}' or (byte)'>' or (byte)')':
                    i++;
                    break;
                case (byte)'/':
                    i++;
                    while (i < data.Length && IsRegular(data[i]))
                        i++;
                    name = Encoding.Latin1.GetString(data, start, i - start);
                    break;
                default:
                    while (i < data.Length && IsRegular(data[i]))
                        i++;
                    if (IsNumber(c))
                    {
                        if (double.TryParse(Encoding.Latin1.GetString(data, start, i - start), NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
                            number = value;
                    }
                    else
                    {
                        isOperand = Is(data, start, i, "true") || Is(data, start, i, "false") || Is(data, start, i, "null");
                    }
                    break;
            }
            if (isOperand)
            {
                if (operands < 0)
                    operands = start;
                op.Operands.Add(new Operand(start, i, number, name));
                continue;
            }

            op.Name = Encoding.Latin1.GetString(data, start, i - start);
            op.From = operands >= 0 ? operands : start;
            op.Start = start;
            op.InlineMask = false;
            if (op.Name == "BI")
            {
                var (end, mask) = SkipInlineImage(data, i);
                op.InlineMask = mask;
                i = end;
            }
            op.End = i;
            visit(op);
            op.Operands.Clear();
            operands = -1;
        }
    }

    // ───────────────────────── Tokens ─────────────────────────

    private static bool IsWhite(byte c) => c is 0 or 9 or 10 or 12 or 13 or 32;

    private static bool IsDelimiter(byte c) => c is (byte)'(' or (byte)')' or (byte)'<' or (byte)'>' or (byte)'[' or (byte)']'
        or (byte)'{' or (byte)'}' or (byte)'/' or (byte)'%';

    private static bool IsRegular(byte c) => !IsWhite(c) && !IsDelimiter(c);

    private static bool IsNumber(byte c) => c is (>= (byte)'0' and <= (byte)'9') or (byte)'+' or (byte)'-' or (byte)'.';

    private static bool Is(byte[] data, int start, int end, string keyword)
    {
        if (end - start != keyword.Length)
            return false;
        for (var k = 0; k < keyword.Length; k++)
        {
            if (data[start + k] != keyword[k])
                return false;
        }
        return true;
    }

    /// <summary>The end of the literal string at <paramref name="i"/> (balanced parentheses, backslash escapes).</summary>
    private static int SkipString(byte[] data, int i)
    {
        var depth = 0;
        for (; i < data.Length; i++)
        {
            switch (data[i])
            {
                case (byte)'\\':
                    i++;
                    break;
                case (byte)'(':
                    depth++;
                    break;
                case (byte)')':
                    if (--depth == 0)
                        return i + 1;
                    break;
            }
        }
        return data.Length;
    }

    private static int SkipHex(byte[] data, int i)
    {
        var end = Array.IndexOf(data, (byte)'>', i + 1);
        return end < 0 ? data.Length : end + 1;
    }

    /// <summary>The end of the dictionary at <paramref name="i"/>, with the dictionaries and strings in it.</summary>
    private static int SkipDictionary(byte[] data, int i)
    {
        var depth = 0;
        while (i < data.Length)
        {
            if (data[i] == '<' && i + 1 < data.Length && data[i + 1] == '<')
            {
                depth++;
                i += 2;
            }
            else if (data[i] == '>' && i + 1 < data.Length && data[i + 1] == '>')
            {
                i += 2;
                if (--depth == 0)
                    return i;
            }
            else if (data[i] == '(')
            {
                i = SkipString(data, i);
            }
            else if (data[i] == '<')
            {
                i = SkipHex(data, i);
            }
            else
            {
                i++;
            }
        }
        return data.Length;
    }

    /// <summary>
    /// After "BI" at <paramref name="i"/>: the end of the inline image (after its "EI") and whether it is an image mask
    /// (/IM true or /ImageMask true in its dictionary).
    /// </summary>
    private static (int End, bool Mask) SkipInlineImage(byte[] data, int i)
    {
        string? key = null;
        var mask = false;
        var image = new Dictionary<string, string>(StringComparer.Ordinal); // its entries of one token each, for its length
        while (i < data.Length)
        {
            if (IsWhite(data[i]))
            {
                i++;
                continue;
            }
            var start = i;
            if (data[i] == '/')
            {
                i++;
                while (i < data.Length && IsRegular(data[i]))
                    i++;
                var name = Encoding.Latin1.GetString(data, start, i - start);
                if (key is "/IM" or "/ImageMask" or "/CS" or "/ColorSpace" or "/F" or "/Filter" or "/Intent")
                {
                    image.TryAdd(key, name); // a name as the value
                    key = null;
                }
                else
                {
                    key = name;
                }
                continue;
            }
            if (data[i] == '(')
            {
                i = SkipString(data, i);
            }
            else if (data[i] == '<')
            {
                i = i + 1 < data.Length && data[i + 1] == '<' ? SkipDictionary(data, i) : SkipHex(data, i);
            }
            else if (IsDelimiter(data[i]))
            {
                if (data[i] == '[' && key is not null)
                    image.TryAdd(key, "["); // an array, whose names are read as keys
                i++;
            }
            else
            {
                while (i < data.Length && IsRegular(data[i]))
                    i++;
                if (Is(data, start, i, "ID"))
                {
                    i++; // the one white-space character before the data
                    break;
                }
                if (key is "/IM" or "/ImageMask" && Is(data, start, i, "true"))
                    mask = true;
                if (key is not null)
                    image.TryAdd(key, Encoding.Latin1.GetString(data, start, i - start));
            }
            key = null;
        }

        // The data ends where its length says, when "EI" is there: bytes that read " EI " can be part of it.
        if (InlineLength(image, mask) is { } length && i + length < data.Length)
        {
            var end = (int)(i + length);
            while (end < data.Length && IsWhite(data[end]))
                end++;
            if (IsEnd(data, end))
                return (end + 2, mask);
        }
        // Otherwise at "EI" between white space with more of a content stream after it (or at the end of the stream).
        var first = -1;
        for (var j = i; j + 1 < data.Length; j++)
        {
            if (!IsEnd(data, j) || (j > i && !IsWhite(data[j - 1])))
                continue;
            if (first < 0)
                first = j;
            if (IsText(data, j + 2, Math.Min(data.Length, j + 14)))
                return (j + 2, mask);
        }
        return (first < 0 ? data.Length : first + 2, mask);
    }

    private static bool IsEnd(byte[] data, int i) =>
        i + 1 < data.Length && data[i] == 'E' && data[i + 1] == 'I' && (i + 2 == data.Length || !IsRegular(data[i + 2]));

    private static bool IsText(byte[] data, int from, int to)
    {
        for (var i = from; i < to; i++)
        {
            if (data[i] is 0 or > (byte)'~' || (data[i] < ' ' && !IsWhite(data[i])))
                return false;
        }
        return true;
    }

    /// <summary>The bytes of an inline image's data: its /L, or its size when the data isn't compressed; null when neither says.</summary>
    private static long? InlineLength(Dictionary<string, string> image, bool mask)
    {
        long? Number(string key, string longKey) =>
            (image.TryGetValue(key, out var text) || image.TryGetValue(longKey, out text))
            && int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : null;

        if (Number("/L", "/Length") is { } stated)
            return stated;
        if (image.ContainsKey("/F") || image.ContainsKey("/Filter") || Number("/W", "/Width") is not { } width || Number("/H", "/Height") is not { } height)
            return null;
        long? components = mask ? 1 : (image.GetValueOrDefault("/CS") ?? image.GetValueOrDefault("/ColorSpace")) switch
        {
            "/G" or "/DeviceGray" => 1,
            "/RGB" or "/DeviceRGB" => 3,
            "/CMYK" or "/DeviceCMYK" => 4,
            "[" => 1, // an inline image's only array is an indexed one
            _ => null,
        };
        var bits = mask ? 1 : Number("/BPC", "/BitsPerComponent");
        return components is null || bits is null or > 16 || width > 1_000_000 ? null : (width * components * bits + 7) / 8 * height;
    }
}
