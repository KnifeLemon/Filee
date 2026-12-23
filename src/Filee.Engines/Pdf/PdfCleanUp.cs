// "Clean up PDF" (#2091): what a PDF holds that isn't drawn on its pages is taken out, and the copy is read back before
// it is handed over. Runs as the first part of the PDF finishing (PdfFinishing), on every PDF a preset with
// PdfOptions.CleanUp writes, whichever engine made it.
//
// Taken out: the document information and every XMP packet (PdfSharpConverter.StripMetadata), attachments (the
// EmbeddedFiles name tree, associated files, file attachment notes, portfolios), JavaScript and every other action
// (document, page, field and annotation actions; a jump to a place in the document stays, on a bookmark too), links and
// comments (every annotation that isn't a form field's), form values (the fields stay, empty, so the copy can be filled
// in again; XFA forms with their data go), page thumbnails, article threads, the apps' private data and earlier saved
// versions: PDFsharp writes the file again whole, with only what the document still refers to. A signed PDF's
// signatures are taken out too, only when the user agreed (PdfOptions.RemoveSignatures); otherwise it is refused, as
// cleaning breaks them.
//
// The check reads the saved copy again and walks every object in it: any of the above still there refuses the file
// (error.pdf_clean_leftover, naming what was found), and the job then writes nothing. Not covered: hidden layers
// (optional content), text drawn off the page or in white, what pages show, and what a photo's own file says (EXIF).

using Filee.Core.Conversion;
using PdfSharp.Pdf;
using PdfSharp.Pdf.Advanced;
using PdfSharp.Pdf.IO;
using Filee.Engines.Pdf.Signing;

namespace Filee.Engines.Pdf;

internal static class PdfCleanUp
{
    /// <summary>Catalog entries that hold nothing a page draws: attachments, scripts, portfolios, threads, private data.</summary>
    private static readonly string[] CatalogExtras =
        ["/AA", "/AF", "/Collection", "/Perms", "/Threads", "/SpiderInfo", "/URI", "/Legal", "/PieceInfo"];

    /// <summary>Page entries of the same kind: actions, associated files, article beads, thumbnails.</summary>
    private static readonly string[] PageExtras = ["/AA", "/AF", "/B", "/Thumb", "/PieceInfo"];

    /// <summary>Entries no object keeps anywhere: additional actions, associated files, JavaScript.</summary>
    private static readonly string[] AnywhereExtras = ["/AA", "/AF", "/JS"];

    /// <summary>A field's values: its value, rich text value, default value and the chosen items of a list.</summary>
    private static readonly string[] FieldValues = ["/V", "/RV", "/DV", "/I"];

    /// <summary>Deepest form field tree walked, and most objects looked at (a hostile file's loops end there).</summary>
    private const int MaxFieldDepth = 64;

    /// <summary>
    /// Rewrites <paramref name="path"/> without what isn't drawn on its pages and checks the result; the file is replaced
    /// only once the check found nothing.
    /// </summary>
    /// <exception cref="ConversionRefusedException">
    /// The PDF is signed and <paramref name="removeSignatures"/> is false (error.pdf_clean_signed), or something was left
    /// (error.pdf_clean_leftover).
    /// </exception>
    public static void Clean(string path, bool removeSignatures, CancellationToken ct)
    {
        if (!removeSignatures && PdfSignatureStamper.HasCertificateSignature(path))
            throw new ConversionRefusedException("error.pdf_clean_signed");
        var cleaned = path + ".clean";
        try
        {
            using (var document = PdfSharpConverter.OpenForChanges(path, ct))
            {
                Remove(document, ct);
                PdfSharpConverter.SaveDated(document, cleaned);
            }
            // PDFsharp names itself as producer (and creator) on every save: the copy shouldn't say what made it either.
            PdfScrub.BlankProducer(cleaned);
            if (Leftover(cleaned, ct) is { } found)
                throw new ConversionRefusedException("error.pdf_clean_leftover", found);
            File.Move(cleaned, path, overwrite: true);
        }
        finally
        {
            // Nothing is left next to the user's file when cleaning fails.
            File.Delete(cleaned);
        }
    }

    /// <summary>Takes out of <paramref name="document"/> everything <see cref="Clean"/> says, signatures included.</summary>
    internal static void Remove(PdfDocument document, CancellationToken ct)
    {
        PdfSharpConverter.StripMetadata(document);
        var catalog = document.Internals.Catalog;
        foreach (var key in CatalogExtras)
            catalog.Elements.Remove(key);

        // Opening at a page stays; an action run on opening doesn't.
        if (Resolve(catalog.Elements["/OpenAction"]) is PdfDictionary open && !IsJump(open))
            catalog.Elements.Remove("/OpenAction");

        // Of the name trees only the named places in the document stay (bookmarks and jumps use them): attachments,
        // scripts, page templates, web capture and media go.
        if (Resolve(catalog.Elements["/Names"]) is PdfDictionary names)
        {
            foreach (var key in names.Elements.Keys.Where(k => k != "/Dests").ToList())
                names.Elements.Remove(key);
        }

        var widgets = new List<PdfDictionary>();
        foreach (var page in document.Pages)
        {
            ct.ThrowIfCancellationRequested();
            foreach (var key in PageExtras)
                page.Elements.Remove(key);
            widgets.AddRange(KeepFieldsOnly(page));
        }

        var needAppearances = false;
        var visited = new HashSet<PdfObject>(ReferenceEqualityComparer.Instance);
        var form = Resolve(catalog.Elements["/AcroForm"]) as PdfDictionary;
        if (form is not null)
        {
            // XFA forms carry their data in their own XML: the copy keeps the ordinary form fields only.
            form.Elements.Remove("/XFA");
            form.Elements.Remove("/SigFlags");
            if (Resolve(form.Elements["/Fields"]) is PdfArray fields)
            {
                foreach (var item in fields.Elements)
                {
                    if (Resolve(item) is PdfDictionary field)
                        needAppearances |= EmptyField(field, null, 1, visited, ct);
                }
            }
        }
        // Fields the form doesn't list, or a PDF without a form left (pages copied from a locked one): from each widget
        // a page still has, up to its field.
        foreach (var widget in widgets)
            needAppearances |= EmptyField(Root(widget), null, 1, visited, ct);
        // The empty text fields have no drawing of their own any more: the viewer draws them.
        if (needAppearances && form is not null)
            form.Elements.SetBoolean("/NeedAppearances", true);

        // Whatever is left anywhere: actions that aren't a jump in the document, additional actions, associated files.
        foreach (var dictionary in Dictionaries(document, ct))
            Sweep(dictionary);
    }

    /// <summary>A page keeps the annotations of its form fields; links, comments and the rest go. Returns those kept.</summary>
    private static List<PdfDictionary> KeepFieldsOnly(PdfPage page)
    {
        var widgets = new List<PdfDictionary>();
        if (Resolve(page.Elements["/Annots"]) is PdfArray annots)
        {
            var kept = new PdfArray(page.Owner);
            foreach (var item in annots.Elements)
            {
                if (Resolve(item) is PdfDictionary annotation && annotation.Elements.GetName("/Subtype") == "/Widget")
                {
                    kept.Elements.Add(item);
                    widgets.Add(annotation);
                }
            }
            if (kept.Elements.Count > 0)
            {
                page.Elements["/Annots"] = kept;
                return widgets;
            }
        }
        page.Elements.Remove("/Annots");
        return widgets;
    }

    /// <summary>The field at the top of a widget's /Parent chain (the widget itself when it has none).</summary>
    private static PdfDictionary Root(PdfDictionary widget)
    {
        var field = widget;
        for (var depth = 0; depth < MaxFieldDepth && Resolve(field.Elements["/Parent"]) is PdfDictionary parent; depth++)
            field = parent;
        return field;
    }

    /// <summary>
    /// Empties a form field and its children: no values, check boxes and radio buttons off, text and list fields without
    /// the drawing of their value. Returns whether a drawing was taken out (the viewer must draw the field then).
    /// </summary>
    private static bool EmptyField(PdfDictionary field, string? inheritedType, int depth, HashSet<PdfObject> visited,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (depth > MaxFieldDepth || !visited.Add(field))
            return false;
        var type = field.Elements.GetName("/FT") is { Length: > 0 } own ? own : inheritedType;
        foreach (var key in FieldValues)
            field.Elements.Remove(key);
        // A signature field keeps its place to be signed again; its signature, lock and seed value go.
        field.Elements.Remove("/Lock");
        field.Elements.Remove("/SV");

        var drawingRemoved = false;
        if (field.Elements.GetName("/Subtype") == "/Widget")
            drawingRemoved |= EmptyWidget(field, type);
        if (Resolve(field.Elements["/Kids"]) is PdfArray kids)
        {
            foreach (var item in kids.Elements)
            {
                if (Resolve(item) is not PdfDictionary kid)
                    continue;
                // A kid with a name or a type is a field of its own; one without is only a widget of this field.
                if (kid.Elements.ContainsKey("/T") || kid.Elements.ContainsKey("/FT"))
                    drawingRemoved |= EmptyField(kid, type, depth + 1, visited, ct);
                else if (visited.Add(kid))
                    drawingRemoved |= EmptyWidget(kid, type);
            }
        }
        return drawingRemoved;
    }

    /// <summary>A field's widget without its value: a button switched off, any other field's drawing taken out.</summary>
    private static bool EmptyWidget(PdfDictionary widget, string? type)
    {
        if (type == "/Btn")
        {
            // Check boxes and radio buttons keep their drawings for on and off, shown off. Push buttons have neither.
            if (widget.Elements.ContainsKey("/AS"))
                widget.Elements["/AS"] = new PdfName("/Off");
            return false;
        }
        var had = widget.Elements.ContainsKey("/AP");
        widget.Elements.Remove("/AP");
        return had;
    }

    /// <summary>Takes out of one dictionary the actions and associated files that may be left anywhere.</summary>
    private static void Sweep(PdfDictionary dictionary)
    {
        foreach (var key in AnywhereExtras)
            dictionary.Elements.Remove(key);
        if (Resolve(dictionary.Elements["/A"]) is PdfDictionary action && action.Elements.ContainsKey("/S"))
        {
            if (IsJump(action))
                action.Elements.Remove("/Next"); // a jump that runs a script after it jumps
            else
                dictionary.Elements.Remove("/A");
        }
    }

    /// <summary>An action that only goes to a place in this document.</summary>
    private static bool IsJump(PdfDictionary action) => action.Elements.GetName("/S") == "/GoTo";

    /// <summary>
    /// What is left in the PDF at <paramref name="path"/> of what cleaning takes out, in a few words for the message, or
    /// null when nothing is.
    /// </summary>
    internal static string? Leftover(string path, CancellationToken ct)
    {
        // One save: an earlier version would follow the first %%EOF, its own cross-reference table pointing back.
        var bytes = File.ReadAllBytes(path);
        if (Count(bytes, "startxref"u8) != 1)
            return "earlier saved versions";

        using var document = PdfSharpConverter.Open(path, PdfDocumentOpenMode.Import, ct);
        // The original's information is all taken out; PDFsharp then writes the time of its own save as /ModDate when
        // it saves a cleaned file again (the watermark, page numbers): that is when the copy was made, nothing more.
        if (document.Info.Elements.FirstOrDefault(e => e.Key != "/ModDate"
                && Resolve(e.Value) is PdfString { Value: var text } && !string.IsNullOrWhiteSpace(text))
            is { Key: { } entry })
            return $"document information ({entry[1..]})";
        var catalog = document.Internals.Catalog;
        foreach (var key in CatalogExtras)
        {
            if (catalog.Elements.ContainsKey(key))
                return key[1..];
        }
        if (Resolve(catalog.Elements["/OpenAction"]) is PdfDictionary open && !IsJump(open))
            return "an action on opening";
        if (Resolve(catalog.Elements["/Names"]) is PdfDictionary names && names.Elements.Keys.FirstOrDefault(k => k != "/Dests") is { } tree)
            return tree == "/EmbeddedFiles" ? "attachments" : tree == "/JavaScript" ? "JavaScript" : tree[1..];
        if (Resolve(catalog.Elements["/AcroForm"]) is PdfDictionary form && form.Elements.ContainsKey("/XFA"))
            return "an XFA form";

        for (var i = 0; i < document.PageCount; i++)
        {
            var page = document.Pages[i];
            if (Resolve(page.Elements["/Annots"]) is PdfArray annots
                && annots.Elements.Select(Resolve).OfType<PdfDictionary>().FirstOrDefault(a => a.Elements.GetName("/Subtype") != "/Widget") is { } note)
                return $"{Kind(note)} on page {i + 1}";
            if (PageExtras.FirstOrDefault(page.Elements.ContainsKey) is { } extra)
                return $"{extra[1..]} on page {i + 1}";
        }

        // Every object in the file, also ones nothing refers to any more. The one XMP packet allowed is the document's,
        // which PDFsharp writes anew on every save (its own values blanked by PdfScrub).
        var packet = Resolve(catalog.Elements["/Metadata"]);
        foreach (var dictionary in Dictionaries(document, ct))
        {
            if ((dictionary.Elements.GetName("/Type") == "/Metadata" && !ReferenceEquals(dictionary, packet))
                || (dictionary.Elements.ContainsKey("/Metadata") && !ReferenceEquals(dictionary, catalog)))
                return "XMP metadata";
            if (dictionary.Elements.ContainsKey("/JS") || dictionary.Elements.GetName("/S") == "/JavaScript")
                return "JavaScript";
            if (dictionary.Elements.ContainsKey("/AA") || dictionary.Elements.ContainsKey("/AF"))
                return "actions";
            if (Resolve(dictionary.Elements["/A"]) is PdfDictionary action && action.Elements.ContainsKey("/S") && !IsJump(action))
                return "actions";
            if (dictionary.Elements.GetName("/Type") == "/EmbeddedFile" || dictionary.Elements.ContainsKey("/EF"))
                return "attachments";
            if (dictionary.Elements.ContainsKey("/ByteRange") && dictionary.Elements.ContainsKey("/Contents"))
                return "a signature";
            if (IsField(dictionary) && FieldValues.Any(dictionary.Elements.ContainsKey))
                return "form values";
            if (dictionary.Elements.GetName("/Subtype") is "/Link" or "/Text" or "/FreeText" or "/FileAttachment" or "/Popup")
                return Kind(dictionary);
        }
        return null;
    }

    /// <summary>A form field (it has a type or a name, and isn't only a page's annotation).</summary>
    private static bool IsField(PdfDictionary dictionary) =>
        dictionary.Elements.ContainsKey("/FT") || (dictionary.Elements.ContainsKey("/T") && dictionary.Elements.ContainsKey("/Parent"))
        || (dictionary.Elements.ContainsKey("/T") && dictionary.Elements.GetName("/Subtype") == "/Widget");

    /// <summary>"a link", "a comment", "an attachment": what an annotation is, for the message.</summary>
    private static string Kind(PdfDictionary annotation) => annotation.Elements.GetName("/Subtype") switch
    {
        "/Link" => "a link",
        "/FileAttachment" => "an attachment",
        _ => "a comment",
    };

    /// <summary>
    /// Every dictionary of <paramref name="document"/>: each object in its cross-reference table and the dictionaries
    /// written straight into them, each once.
    /// </summary>
    private static List<PdfDictionary> Dictionaries(PdfDocument document, CancellationToken ct)
    {
        var found = new List<PdfDictionary>();
        var seen = new HashSet<PdfItem>(ReferenceEqualityComparer.Instance);
        var stack = new Stack<PdfItem>(document.Internals.GetAllObjects());
        stack.Push(document.Internals.Catalog);
        stack.Push(document.Info);
        while (stack.TryPop(out var item))
        {
            ct.ThrowIfCancellationRequested();
            // References are followed through the cross-reference table, not here: each object is in it once.
            if (item is PdfReference || !seen.Add(item))
                continue;
            if (item is PdfDictionary dictionary)
            {
                found.Add(dictionary);
                foreach (var value in dictionary.Elements.Values)
                {
                    if (value is PdfDictionary or PdfArray)
                        stack.Push(value);
                }
            }
            else if (item is PdfArray array)
            {
                foreach (var value in array.Elements)
                {
                    if (value is PdfDictionary or PdfArray)
                        stack.Push(value);
                }
            }
        }
        return found;
    }

    /// <summary>The object a reference points to, or the item itself.</summary>
    private static PdfItem? Resolve(PdfItem? item) => item is PdfReference reference ? reference.Value : item;

    /// <summary>How often <paramref name="word"/> occurs in <paramref name="bytes"/>.</summary>
    private static int Count(ReadOnlySpan<byte> bytes, ReadOnlySpan<byte> word)
    {
        var count = 0;
        int at;
        while ((at = bytes.IndexOf(word)) >= 0)
        {
            count++;
            bytes = bytes[(at + word.Length)..];
        }
        return count;
    }
}
