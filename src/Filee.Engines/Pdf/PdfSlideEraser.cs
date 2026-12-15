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

    /// <summary>The page's content stream, or null when it draws nothing.</summary>
    internal static byte[]? Content(PdfPage page)
    {
        switch (PdfCompressor.Resolve(page.Elements["/Contents"]))
        {
            case PdfDictionary { Stream: not null } single:
                return single.Stream.UnfilteredValue;
            case PdfArray parts:
                // A page's streams are one content stream cut anywhere between tokens: joined with a line break between.
                using (var content = new MemoryStream())
                {
                    foreach (var part in parts.Elements.Select(PdfCompressor.Resolve).OfType<PdfDictionary>())
                    {
                        if (part.Stream is null)
                            continue;
                        content.Write(part.Stream.UnfilteredValue);
                        content.WriteByte((byte)'\n');
                    }
                    return content.ToArray();
                }
            default:
                return null;
        }
    }

    /// <summary>The page's resources, also when it inherits them from the page tree.</summary>
    internal static PdfDictionary? Resources(PdfPage page)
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

    /// <summary>The XObject <paramref name="name"/> ("/Im1") of <paramref name="resources"/>.</summary>
    internal static PdfDictionary? XObject(PdfDictionary? resources, string name) =>
        resources is not null && PdfCompressor.Resolve(resources.Elements["/XObject"]) is PdfDictionary xObjects
            ? PdfCompressor.Resolve(xObjects.Elements[name]) as PdfDictionary
            : null;

    internal static bool IsMask(PdfDictionary image) => PdfCompressor.Resolve(image.Elements["/ImageMask"]) is PdfBoolean { Value: true };

    private sealed class Eraser(PdfDocument? document)
    {
        private readonly HashSet<PdfDictionary> _forms = new(ReferenceEqualityComparer.Instance);

        public void ErasePage(PdfPage page, bool erasePictures)
        {
            if (Content(page) is not { } content)
                return; // nothing drawn
            var erased = Erase(content, Resources(page), erasePictures, 0);
            var stream = new PdfDictionary(document!);
            stream.CreateStream(erased);
            document!.Internals.AddObject(stream);
            page.Elements["/Contents"] = stream.Reference;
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

        /// <summary><paramref name="data"/> without its text-showing operators, and without its pictures if asked.</summary>
        public byte[] Erase(byte[] data, PdfDictionary? resources, bool erasePictures, int depth)
        {
            var output = new MemoryStream(data.Length);
            var copied = 0; // data[copied..] has not been written yet

            void Cut(int from, int to)
            {
                output.Write(data, copied, from - copied);
                output.WriteByte((byte)' ');
                copied = to;
            }

            PdfContentTokens.Walk(data, op =>
            {
                switch (op.Name)
                {
                    case "Tj" or "TJ" or "'" or "\"":
                        Cut(op.From, op.End);
                        break;
                    case "BI":
                        if (erasePictures && !op.InlineMask)
                            Cut(op.Start, op.End);
                        break;
                    case "Do" when op.LastName is { } name && XObject(resources, name) is { } xObject:
                        var subtype = PdfCompressor.Resolve(xObject.Elements["/Subtype"]) is PdfName n ? n.Value : null;
                        if (subtype == "/Image" && erasePictures && !IsMask(xObject))
                            Cut(op.From, op.End);
                        else if (subtype == "/Form")
                            EraseForm(xObject, resources, erasePictures, depth + 1);
                        break;
                }
            });

            output.Write(data, copied, data.Length - copied);
            return output.ToArray();
        }
    }
}
