// Form fields without a drawn appearance (AP), for PDF → SVG and PDF → PPTX: a form filled in by a script often has only
// the values, and viewers draw them from the field's entries. PdfPig reads what is in the file, so the appearances are
// made first (PdfAAppearances, on PDFsharp's objects) and PdfPig reads a copy with them, in memory. A PDF without such
// fields, which its field tree shows without opening its pages, is read as it is.
//
// - Without an appearance: text fields, choice fields, check boxes, radio buttons and push buttons.
// - NeedAppearances says that values were set without drawing them: text and choice fields that have a value are drawn
//   anew even when they have an appearance, which may show an old one.
// - Values are drawn as they are: scripts that format or calculate them aren't run. Signature fields aren't drawn.
//
// shortcut: copying the PDF costs its size again in memory. If that hurts, give PdfPig the appearances one by one
// (IPdfTokenScanner.ReplaceToken).

using Filee.Engines.Pdf.PostScript;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Tokenization.Scanner;
using UglyToad.PdfPig.Tokens;
using PigDocument = UglyToad.PdfPig.PdfDocument;

namespace Filee.Engines.Pdf;

/// <summary>Draws the form fields a PDF has only the values of (see the top).</summary>
internal static class PdfFieldAppearances
{
    /// <summary>Fields and widgets looked at, and drawn, at most; later ones are left out.</summary>
    internal const int MaxFields = 10_000;

    /// <summary>The size of the appearances made for one PDF at most.</summary>
    internal const long MaxDrawnBytes = 32L * 1024 * 1024;

    private const int Hidden = 1 << 1, NoView = 1 << 5;

    /// <summary>Whether <paramref name="pdf"/> has a form field to draw. It may say so for one that turns out to need nothing.</summary>
    public static bool Missing(PigDocument pdf)
    {
        var scanner = pdf.Structure.TokenScanner;
        IToken? Resolved(DictionaryToken dictionary, string key) => dictionary.TryGet(NameToken.Create(key), out var token) ? Value(token, scanner) : null;

        if (Resolved(pdf.Structure.Catalog.CatalogDictionary, "AcroForm") is not DictionaryToken form || Resolved(form, "Fields") is not ArrayToken fields)
            return false;
        var redraw = Resolved(form, "NeedAppearances") is BooleanToken { Data: true };
        var seen = new HashSet<IndirectReference>();
        var open = new Stack<IToken>(fields.Data.Take(MaxFields).Reverse());
        for (var looked = 0; looked < MaxFields && open.TryPop(out var item); looked++)
        {
            if (item is IndirectReferenceToken reference && !seen.Add(reference.Data) || Value(item, scanner) is not DictionaryToken field)
                continue;
            if (Resolved(field, "Kids") is ArrayToken kids)
            {
                foreach (var kid in kids.Data.Take(MaxFields - open.Count))
                    open.Push(kid);
            }
            if (!field.ContainsKey(NameToken.Create("Rect")))
                continue;
            if (redraw || Resolved(field, "AP") is not DictionaryToken looks || Resolved(looks, "N") is not (StreamToken or DictionaryToken))
                return true;
        }
        return false;
    }

    private static IToken? Value(IToken token, IPdfTokenScanner scanner) => token is IndirectReferenceToken reference ? scanner.Get(reference.Data)?.Data : token;

    /// <summary>
    /// The PDF at <paramref name="path"/> with an appearance for each such field; null when it has none after all, or
    /// PDFsharp can't read or write it (the fields stay undrawn then).
    /// </summary>
    public static byte[]? Draw(string path, CancellationToken cancellationToken = default)
    {
        try
        {
            using var document = PdfSharpConverter.Open(path, PdfDocumentOpenMode.Modify, cancellationToken);
            var form = PdfCompressor.Resolve(document.Internals.Catalog.Elements["/AcroForm"]) as PdfDictionary;
            var redraw = form is not null && PdfObjects.Boolean(form, "/NeedAppearances", false);
            var (looked, drawn, bytes) = (0, 0, 0L);
            foreach (var page in document.Pages)
            {
                if (PdfCompressor.Resolve(page.Elements["/Annots"]) is not PdfArray annotations)
                    continue;
                foreach (var item in annotations.Elements)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (PdfCompressor.Resolve(item) is not PdfDictionary widget || PdfObjects.Name(widget, "/Subtype") != "Widget")
                        continue;
                    if (++looked > MaxFields || bytes > MaxDrawnBytes)
                        break;
                    if (Appearance(document, widget, form, redraw) is not { } normal)
                        continue;
                    var appearance = new PdfDictionary(document);
                    appearance.Elements["/N"] = normal;
                    widget.Elements["/AP"] = appearance;
                    drawn++;
                    bytes += (PdfCompressor.Resolve(normal) as PdfDictionary)?.Stream?.Length ?? 0;
                }
            }
            if (drawn == 0)
                return null;
            using var copy = new MemoryStream();
            PdfSharpConverter.SaveDated(document, copy, closeStream: false);
            return copy.ToArray();
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
        {
            return null;
        }
    }

    private static PdfItem? Appearance(PdfDocument document, PdfDictionary widget, PdfDictionary? form, bool redraw)
    {
        if (((int)PdfObjects.Number(widget, "/F", 0) & (Hidden | NoView)) != 0)
            return null;
        var type = (PdfAAppearances.Inherited(widget, "/FT") as PdfName)?.Value;
        if (type is not ("/Tx" or "/Ch" or "/Btn"))
            return null;
        var normal = PdfCompressor.Resolve((PdfCompressor.Resolve(widget.Elements["/AP"]) as PdfDictionary)?.Elements["/N"]);
        // An old look is better than none for a value that is gone.
        if (normal is PdfDictionary && !(redraw && type != "/Btn" && PdfAAppearances.Inherited(widget, "/V") is not null))
            return null;
        try
        {
            return PdfAAppearances.Make(document, widget, "/Widget", form, anyText: true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
        {
            return null; // a damaged field is left out, not the form
        }
    }
}
