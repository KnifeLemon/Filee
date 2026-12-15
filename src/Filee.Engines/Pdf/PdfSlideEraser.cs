// Takes the text and the pictures out of PDF pages, for the background of PdfSlidesConverter's editable slides: the
// text boxes and pictures PdfDocumentReader.ReadSlides puts on a slide lie over the page rendered without them, so
// nothing shows twice. Everything else the page draws (lines, shapes, fills, shadings, annotations) stays, and so do
// the text and the pictures the slide leaves in the background (a watermark, a photo with a logo painted over it).
//
// The content streams are scanned token by token and only these operators are cut out, with their operands:
// - the text-showing operators Tj, TJ, ' and " (the text objects around them, fonts and positions stay, so a colour
//   set inside a text object still applies to what is drawn after it, as in the PDF). In a stream some of whose text
//   stays, they are painted invisibly (3 Tr) instead: each one moves the text position on, and what stays would
//   otherwise slide into the place of the text taken out before it;
// - Do of an image XObject and inline images (BI … ID … EI), except image masks, which ReadSlides leaves in the
//   background too.
// Which ones is asked by the content stream they are in (PdfSlidePainting.Part: a page's own, or a form's) and their
// place in it, counted as PdfSlidePainting counts them. Form XObjects the pages draw are erased once, also when several
// pages draw them: the caller keeps a form's text wherever one page keeps it, and a form's picture wherever one page
// keeps it (a picture shown twice is better than one lost). A form that isn't an object of its own keeps everything.
// Every other byte is copied as it is, so what is left renders exactly as before.

using System.Globalization;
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
    /// <paramref name="pdf"/> with the text and the pictures of <paramref name="pages"/> (zero-based) erased, except the
    /// text-showing operators and pictures <paramref name="keepText"/> and <paramref name="keepPicture"/> keep: they
    /// are given the content stream and the place in it (counted from 0). Throws when PDFsharp can't read or write the file.
    /// </summary>
    public static byte[] Erase(byte[] pdf, IEnumerable<int> pages, Func<PdfSlidePainting.Part, int, bool> keepText,
        Func<PdfSlidePainting.Part, int, bool> keepPicture)
    {
        using var input = new MemoryStream(pdf, writable: false);
        using var document = PdfReader.Open(input, PdfDocumentOpenMode.Modify);
        var eraser = new Eraser(document, keepText, keepPicture);
        foreach (var index in pages.Where(p => p >= 0 && p < document.PageCount).Distinct())
            eraser.ErasePage(document.Pages[index], index);
        using var output = new MemoryStream();
        PdfSharpConverter.SaveDated(document, output, closeStream: false);
        return output.ToArray();
    }

    /// <summary>
    /// A content stream without its text-showing operators, and without its inline images if asked (image XObjects
    /// need the resources the stream is drawn with, which <see cref="Erase"/> has).
    /// </summary>
    internal static byte[] EraseContent(byte[] content, bool erasePictures) =>
        EraseContent(content, (_, _) => false, (_, _) => !erasePictures);

    /// <summary>A content stream (page 0's) without the text-showing operators and inline images it doesn't keep.</summary>
    internal static byte[] EraseContent(byte[] content, Func<PdfSlidePainting.Part, int, bool> keepText, Func<PdfSlidePainting.Part, int, bool> keepPicture) =>
        new Eraser(null, keepText, keepPicture).Erase(content, null, PdfSlidePainting.Part.Page(0), 0, "0");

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

    private sealed class Eraser(PdfDocument? document, Func<PdfSlidePainting.Part, int, bool> keepText, Func<PdfSlidePainting.Part, int, bool> keepPicture)
    {
        private readonly HashSet<PdfDictionary> _forms = new(ReferenceEqualityComparer.Instance);

        public void ErasePage(PdfPage page, int index)
        {
            if (Content(page) is not { } content)
                return; // nothing drawn
            var erased = Erase(content, Resources(page), PdfSlidePainting.Part.Page(index), 0, "0");
            var stream = new PdfDictionary(document!);
            stream.CreateStream(erased);
            document!.Internals.AddObject(stream);
            page.Elements["/Contents"] = stream.Reference;
        }

        private void EraseForm(PdfDictionary form, PdfDictionary? inherited, int depth, string textMode)
        {
            if (depth > MaxDepth || form.Stream is null || !_forms.Add(form))
                return;
            var part = PdfSlidePainting.Part.Of(form);
            if (part == PdfSlidePainting.Part.Unknown)
                return; // everything in it stays
            var resources = PdfCompressor.Resolve(form.Elements["/Resources"]) as PdfDictionary ?? inherited;
            var erased = Erase(form.Stream.UnfilteredValue, resources, part, depth, textMode);
            form.Stream.Value = erased;
            form.Elements.Remove("/Filter");
            form.Elements.Remove("/DecodeParms");
            form.Elements.SetInteger("/Length", erased.Length);
        }

        /// <summary><paramref name="data"/>, content stream <paramref name="part"/>, without the text-showing operators and pictures it doesn't keep.</summary>
        /// <param name="textMode">The text rendering mode (the operand of Tr) the stream starts with.</param>
        public byte[] Erase(byte[] data, PdfDictionary? resources, PdfSlidePainting.Part part, int depth, string textMode)
        {
            var output = new MemoryStream(data.Length);
            var copied = 0; // data[copied..] has not been written yet
            var (texts, pictures) = (0, 0); // counted as PdfSlidePainting counts them
            var textStays = KeepsText(data, part);
            var saved = new Stack<string>();

            void Cut(int from, int to)
            {
                output.Write(data, copied, from - copied);
                output.WriteByte((byte)' ');
                copied = to;
            }

            // Painted invisibly, it still moves the text position on, for the text that stays after it.
            void Hide(int from, int to)
            {
                output.Write(data, copied, from - copied);
                output.Write(Encoding.Latin1.GetBytes(" 3 Tr "));
                output.Write(data, from, to - from);
                output.Write(Encoding.Latin1.GetBytes($" {textMode} Tr "));
                copied = to;
            }

            PdfContentTokens.Walk(data, op =>
            {
                switch (op.Name)
                {
                    case "Tj" or "TJ" or "'" or "\"":
                        if (keepText(part, texts++))
                            break;
                        if (textStays)
                            Hide(op.From, op.End);
                        else
                            Cut(op.From, op.End);
                        break;
                    case "Tr" when op.Numbers(1) is { } mode:
                        textMode = ((int)mode[0]).ToString(CultureInfo.InvariantCulture);
                        break;
                    case "q":
                        saved.Push(textMode);
                        break;
                    case "Q" when saved.Count > 0:
                        textMode = saved.Pop();
                        break;
                    case "BI":
                        if (!keepPicture(part, pictures++) && !op.InlineMask)
                            Cut(op.Start, op.End);
                        break;
                    case "Do" when op.LastName is { } name && XObject(resources, name) is { } xObject:
                        var subtype = PdfCompressor.Resolve(xObject.Elements["/Subtype"]) is PdfName n ? n.Value : null;
                        if (subtype == "/Image" && !keepPicture(part, pictures++) && !IsMask(xObject))
                            Cut(op.From, op.End);
                        else if (subtype == "/Form")
                            EraseForm(xObject, resources, depth + 1, textMode);
                        break;
                }
            });

            output.Write(data, copied, data.Length - copied);
            return output.ToArray();
        }

        private bool KeepsText(byte[] data, PdfSlidePainting.Part part)
        {
            var (texts, keeps) = (0, false);
            PdfContentTokens.Walk(data, op =>
            {
                if (op.Name is "Tj" or "TJ" or "'" or "\"")
                    keeps |= keepText(part, texts++);
            });
            return keeps;
        }
    }
}
