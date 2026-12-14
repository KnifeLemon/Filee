// Takes the text and the pictures out of PDF pages, for the background of PdfSlidesConverter's editable slides: the
// text boxes and pictures PdfDocumentReader.ReadSlides puts on a slide lie over the page rendered without them, so
// nothing shows twice. Everything else the page draws (lines, shapes, fills, shadings, annotations) stays.
//
// The content streams are scanned token by token and only these operators are cut out, with their operands:
// - the text-showing operators Tj, TJ, ' and " (the text objects around them, fonts and positions stay, so a colour
//   set inside a text object still applies to what is drawn after it, as in the PDF);
// - Do of an image XObject and inline images (BI … ID … EI), except image masks, which ReadSlides leaves in the
//   background too.
// Form XObjects the pages draw are erased the same way (a form drawn by a page that keeps its pictures, and by one
// that doesn't, keeps them: a picture shown twice is better than one lost). Every other byte is copied as it is, so
// what is left renders exactly as before.

using System.Text;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;

namespace Filee.Engines.Pdf;

/// <summary>Erases the text, and the pictures, of PDF pages.</summary>
internal static class PdfSlideEraser
{
    /// <summary>Forms drawing forms deeper than this are left as they are.</summary>
    private const int MaxDepth = 12;

    /// <summary>
    /// <paramref name="pdf"/> with the text of <paramref name="pages"/> (zero-based) erased, and their pictures too
    /// unless <paramref name="keepPictures"/> says a page keeps them. Throws when PDFsharp can't read or write the file.
    /// </summary>
    public static byte[] Erase(byte[] pdf, IEnumerable<int> pages, Func<int, bool> keepPictures)
    {
        using var input = new MemoryStream(pdf, writable: false);
        using var document = PdfReader.Open(input, PdfDocumentOpenMode.Modify);
        var eraser = new Eraser(document);
        // Pages that keep their pictures first: the forms they draw are erased keeping them, also where other pages draw them.
        foreach (var index in pages.Where(p => p >= 0 && p < document.PageCount).Distinct().OrderBy(p => keepPictures(p) ? 0 : 1))
            eraser.ErasePage(document.Pages[index], erasePictures: !keepPictures(index));
        using var output = new MemoryStream();
        PdfSharpConverter.SaveDated(document, output, closeStream: false);
        return output.ToArray();
    }

    /// <summary>
    /// A content stream without its text-showing operators, and without its inline images if asked (image XObjects
    /// need the resources the stream is drawn with, which <see cref="Erase(byte[], IEnumerable{int}, Func{int, bool})"/> has).
    /// </summary>
    internal static byte[] EraseContent(byte[] content, bool erasePictures) => new Eraser(null).Erase(content, null, erasePictures, 0);

    private sealed class Eraser(PdfDocument? document)
    {
        private readonly HashSet<PdfDictionary> _forms = new(ReferenceEqualityComparer.Instance);

        public void ErasePage(PdfPage page, bool erasePictures)
        {
            using var content = new MemoryStream();
            switch (PdfCompressor.Resolve(page.Elements["/Contents"]))
            {
                case PdfDictionary { Stream: not null } single:
                    content.Write(single.Stream.UnfilteredValue);
                    break;
                case PdfArray parts:
                    // A page's streams are one content stream cut anywhere between tokens: joined with a space between.
                    foreach (var part in parts.Elements.Select(PdfCompressor.Resolve).OfType<PdfDictionary>())
                    {
                        if (part.Stream is null)
                            continue;
                        content.Write(part.Stream.UnfilteredValue);
                        content.WriteByte((byte)'\n');
                    }
                    break;
                default:
                    return; // nothing drawn
            }

            var erased = Erase(content.ToArray(), Resources(page), erasePictures, 0);
            var stream = new PdfDictionary(document!);
            stream.CreateStream(erased);
            document!.Internals.AddObject(stream);
            page.Elements["/Contents"] = stream.Reference;
        }

        /// <summary>The page's resources, also when it inherits them from the page tree.</summary>
        private static PdfDictionary? Resources(PdfPage page)
        {
            PdfDictionary? node = page;
            for (var depth = 0; node is not null && depth < 64; depth++)
            {
                if (PdfCompressor.Resolve(node.Elements["/Resources"]) is PdfDictionary resources)
                    return resources;
                node = PdfCompressor.Resolve(node.Elements["/Parent"]) as PdfDictionary;
            }
            return null;
        }

        private void EraseForm(PdfDictionary form, PdfDictionary? inherited, bool erasePictures, int depth)
        {
            if (depth > MaxDepth || form.Stream is null || !_forms.Add(form))
                return;
            var resources = PdfCompressor.Resolve(form.Elements["/Resources"]) as PdfDictionary ?? inherited;
            var erased = Erase(form.Stream.UnfilteredValue, resources, erasePictures, depth);
            form.Stream.Value = erased;
            form.Elements.Remove("/Filter");
            form.Elements.Remove("/DecodeParms");
            form.Elements.SetInteger("/Length", erased.Length);
        }

        /// <summary>The XObject <paramref name="name"/> ("/Im1") of <paramref name="resources"/>.</summary>
        private static PdfDictionary? XObject(PdfDictionary? resources, string name) =>
            resources is not null && PdfCompressor.Resolve(resources.Elements["/XObject"]) is PdfDictionary xObjects
                ? PdfCompressor.Resolve(xObjects.Elements[name]) as PdfDictionary
                : null;

        private static bool IsMask(PdfDictionary image) => PdfCompressor.Resolve(image.Elements["/ImageMask"]) is PdfBoolean { Value: true };

        /// <summary><paramref name="data"/> without its text-showing operators, and without its pictures if asked.</summary>
        public byte[] Erase(byte[] data, PdfDictionary? resources, bool erasePictures, int depth)
        {
            var output = new MemoryStream(data.Length);
            var copied = 0; // data[copied..] has not been written yet
            var operands = -1; // where the operands of the coming operator start
            string? name = null; // the last name operand
            var i = 0;

            void Cut(int from, int to)
            {
                output.Write(data, copied, from - copied);
                output.WriteByte((byte)' ');
                copied = to;
            }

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
                        isOperand = IsNumber(c) || Is(data, start, i, "true") || Is(data, start, i, "false") || Is(data, start, i, "null");
                        break;
                }
                if (isOperand)
                {
                    if (operands < 0)
                        operands = start;
                    continue;
                }

                var from = operands >= 0 ? operands : start;
                if (Is(data, start, i, "Tj") || Is(data, start, i, "TJ") || Is(data, start, i, "'") || Is(data, start, i, "\""))
                {
                    Cut(from, i);
                }
                else if (Is(data, start, i, "BI"))
                {
                    var (end, mask) = SkipInlineImage(data, i);
                    if (erasePictures && !mask)
                        Cut(start, end);
                    i = end;
                }
                else if (Is(data, start, i, "Do") && name is not null && XObject(resources, name) is { } xObject)
                {
                    var subtype = PdfCompressor.Resolve(xObject.Elements["/Subtype"]) is PdfName n ? n.Value : null;
                    if (subtype == "/Image" && erasePictures && !IsMask(xObject))
                        Cut(from, i);
                    else if (subtype == "/Form")
                        EraseForm(xObject, resources, erasePictures, depth + 1);
                }
                operands = -1;
                name = null;
            }

            output.Write(data, copied, data.Length - copied);
            return output.ToArray();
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
                if (key is "/IM" or "/ImageMask")
                    key = null; // a name as the value
                else
                    key = name;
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
            }
            key = null;
        }

        // The data ends at "EI" between white space (or at the end of the stream).
        for (var j = i; j + 1 < data.Length; j++)
        {
            if (data[j] == 'E' && data[j + 1] == 'I' && (j == i || IsWhite(data[j - 1])) && (j + 2 == data.Length || !IsRegular(data[j + 2])))
                return (j + 2, mask);
        }
        return (data.Length, mask);
    }
}
