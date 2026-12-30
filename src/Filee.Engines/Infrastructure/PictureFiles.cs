// Tells files made of pictures alone from files with text (#2451), for JobQueue's "this file is made of pictures".
//
// "The result has no text" must never be said of a result that has some, so text counts wherever a conversion keeps it,
// and in doubt it counts. Text counts on a stamp too; "Recognize text" is stricter there
// (TesseractConverter.PagesWithText). A file without text and without anything drawn (blank pages) isn't made of
// pictures.

using System.IO.Compression;
using System.Xml;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Ebooks;
using Filee.Engines.Office;
using Filee.Engines.Pdf;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;

namespace Filee.Engines.Infrastructure;

/// <summary>Finds files that hold pictures and no text.</summary>
internal static class PictureFiles
{
    /// <inheritdoc cref="IPictureCheck.HoldsOnlyPictures"/>
    public static bool? HoldsOnlyPictures(string path, string from, string to, Preset preset, CancellationToken cancellationToken) => from switch
    {
        "pdf" => PdfIsPictures(path, to, preset, cancellationToken),
        _ when DocxNoteMarks.Reads(from) => PackageIsPictures(path, "word/", "document", DescriptionsAreText(to, preset), p => IsWordText(p, to), cancellationToken),
        "pptx" or "pptm" or "potx" or "potm" or "ppsx" or "ppsm" => PackageIsPictures(path, "ppt/", "presentation", DescriptionsAreText(to, preset), IsSlideText, cancellationToken),
        _ when EbookConverter.Comics.Contains(from) => true,
        _ => null,
    };

    private static bool? PdfIsPictures(string path, string to, Preset preset, CancellationToken cancellationToken)
    {
        // The invisible text of a searchable scan, where the converters read it: TXT and Markdown without pictures
        // always (PdfTextConverter), picture slides into their notes (PdfSlidesConverter, also for a page that can't
        // become an editable slide), the rest with "Recognize text".
        var textOnly = to == "txt" || (to == "md" && preset.Document.LeaveOutPictures);
        var hiddenText = to switch
        {
            "pptx" => true,
            _ => textOnly || preset.Pdf.Ocr,
        };
        PdfPreflight.Check(path, cancellationToken, forPdfPig: true);
        using var file = new BlockStream(path, cancellationToken);
        // Cut off, such as a stopped download: PdfPig would search all of it, and the conversion does so anyway.
        if (!HasEnd(file))
            return null;
        using var pdf = PdfDocumentReader.Open(path, file);
        // Slides are the only one of these with a page range, and they keep all text, whichever way it runs.
        var slides = to == "pptx";
        var pages = slides ? PageRange.Parse(preset.Pdf.PageRange, pdf.NumberOfPages) : [.. Enumerable.Range(0, pdf.NumberOfPages)];
        bool drawn = false, atEdges = false;
        foreach (var index in pages)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var page = pdf.GetPage(index + 1);
            var visible = page.Letters.Where(l => !string.IsNullOrWhiteSpace(l.Value) && l.RenderingMode != TextRenderingMode.Neither);
            bool letters = visible.Any(), sideways = visible.Any(l => l.TextOrientation != TextOrientation.Horizontal);
            if (PdfDocumentReader.HasText(page, hiddenText, out var atEdge) || (slides && (letters || atEdge)))
                return false;
            atEdges |= atEdge;
            // Counted, not resolved: GetImages follows a colour space or a mask that refers to itself without end.
            // Letters that run sideways are drawn all the same; a page number alone leaves the page blank.
            drawn = drawn || sideways || (letters && !atEdge) || page.NumberOfImages > 0 || page.Paths.Any(PdfDocumentReader.IsVisible);
        }
        return drawn && !(atEdges && PdfDocumentReader.KeepsText(pdf, path, textOnly, preset.Pdf.Ocr, cancellationToken));
    }

    /// <summary>The last 64 KB say where the table of objects starts, as the end of every whole PDF does.</summary>
    private static bool HasEnd(Stream file)
    {
        var end = new byte[Math.Min(file.Length, 64 * 1024)];
        file.Seek(-end.Length, SeekOrigin.End);
        file.ReadExactly(end);
        file.Position = 0;
        return end.AsSpan().LastIndexOf("startxref"u8) >= 0;
    }

    /// <summary>
    /// A picture's description becomes text, also in what is made through Markdown. In Markdown and HTML themselves it
    /// stays the picture's label; the others here drop it.
    /// </summary>
    private static bool DescriptionsAreText(string to, Preset preset) =>
        to == "md" ? preset.TargetFormat is not ("md" or "html") : to is not ("html" or "docx" or "hwpx" or "epub" or "fb2");

    private static bool? PackageIsPictures(string path, string root, string main, bool descriptions, Func<string, bool> holdsText,
        CancellationToken cancellationToken)
    {
        using var zip = ZipFile.OpenRead(path);
        // Laid out in other folders than Office's and the SDK's: not looked into. The name may carry a number
        // (word/document2.xml).
        if (!zip.Entries.Any(e => e.FullName.StartsWith(root + main, StringComparison.OrdinalIgnoreCase)
                                  && e.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)))
            return null;
        if (!zip.Entries.Any(e => e.FullName.StartsWith(root + "media/", StringComparison.OrdinalIgnoreCase)
                                  || e.FullName.StartsWith("media/", StringComparison.OrdinalIgnoreCase)))
            return false;
        var left = BoundedXml.MaxPartBytes; // for all parts together; over it the file isn't looked into
        foreach (var part in zip.Entries.Where(e => holdsText(e.FullName)))
        {
            left -= part.Length;
            if (left < 0)
                return null;
            cancellationToken.ThrowIfCancellationRequested();
            if (part.FullName.StartsWith(root + "charts/", StringComparison.OrdinalIgnoreCase) || HasText(part, descriptions, cancellationToken))
                return false;
        }
        return true;
    }

    /// <summary>
    /// The document, its notes, charts and diagrams, and for HWPX, the only one to keep them, its headers and footers.
    /// Comments and the building blocks of a template are never in the result.
    /// </summary>
    private static bool IsWordText(string part, string to)
    {
        bool In(string start) => part.StartsWith("word/" + start, StringComparison.OrdinalIgnoreCase);
        return In("") && part.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) && !In("glossary/") && !In("comments")
               && (to == "hwpx" || !(In("header") || In("footer")));
    }

    /// <summary>The slides, their notes, charts and diagrams, and what their masters and layouts add.</summary>
    private static bool IsSlideText(string part) =>
        part.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)
        && new[] { "slides/", "notesSlides/", "charts/", "diagrams/", "slideMasters/", "slideLayouts/" }
            .Any(f => part.StartsWith("ppt/" + f, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// True at the first w:t, a:t or m:t with a character in it, old WordArt (v:textpath) or, with
    /// <paramref name="descriptions"/>, a picture's description. The prompts of masters and layouts and the page number
    /// of the notes don't count: they are never in the result.
    /// </summary>
    private static bool HasText(ZipArchiveEntry part, bool descriptions, CancellationToken cancellationToken)
    {
        using var stream = part.Open();
        using var xml = XmlReader.Create(stream, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = BoundedXml.MaxPartBytes,
        });
        bool In(string folder) => part.FullName.StartsWith("ppt/" + folder, StringComparison.OrdinalIgnoreCase);
        // Not in the result: the prompts in the placeholders of a master or a layout, and the page number of the notes.
        bool prompts = In("slideMasters/") || In("slideLayouts/"), notes = In("notesSlides/");
        bool inText = false, skipping = false;
        var characters = new char[4096];
        while (xml.Read())
        {
            cancellationToken.ThrowIfCancellationRequested();
            switch (xml.NodeType)
            {
                case XmlNodeType.Element:
                    if ((xml.LocalName == "textpath" && !string.IsNullOrWhiteSpace(xml.GetAttribute("string")))
                        || (descriptions && !string.IsNullOrWhiteSpace(xml.GetAttribute("descr"))))
                        return true;
                    if (xml.LocalName == "ph" && (prompts || (notes && xml.GetAttribute("type") == "sldNum")))
                        skipping = true;
                    inText = xml is { LocalName: "t", IsEmptyElement: false };
                    break;
                case XmlNodeType.EndElement:
                    inText = false;
                    if (xml.LocalName is "sp" or "pic" or "graphicFrame")
                        skipping = false;
                    break;
                case XmlNodeType.Text or XmlNodeType.CDATA when inText && !skipping:
                    for (int read; (read = xml.ReadValueChunk(characters, 0, characters.Length)) > 0;)
                        if (!characters.AsSpan(0, read).IsWhiteSpace())
                            return true;
                    break;
            }
        }
        return false;
    }
}
