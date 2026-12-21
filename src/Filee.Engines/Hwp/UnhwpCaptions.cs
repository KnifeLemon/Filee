// Floating pictures in HWPX keep their caption inside <hp:pic>. Unhwp stops reading the anchor paragraph at the
// caption's nested </hp:p>, so text after the picture is lost (issue #2081). Before Unhwp parses the file, move each
// such caption's paragraphs after the anchor paragraph: the anchor keeps the text on both sides of the picture and the
// caption follows it, as it does when Filee reads the document itself.
//
// For plain text (#2384) the copy also leaves out the empty paragraphs at the start and end of each table cell: Unhwp
// writes each paragraph as a line, so they came out as blank lines between the rows.

using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Filee.Engines.Ebooks;
using Filee.Engines.Infrastructure;
using Filee.Engines.Office;

namespace Filee.Engines.Hwp;

/// <summary>Moves picture captions out of the paragraph Unhwp would stop reading at them.</summary>
internal static class UnhwpCaptions
{
    /// <summary>
    /// A copy of the package at <paramref name="hwpx"/> in a new folder of <paramref name="workDirectory"/> whose
    /// floating-picture captions follow their anchor paragraph; null when there is nothing to move, or the file is not
    /// a package Filee can read this way (Unhwp then reads it as it is). With <paramref name="trimCells"/>, table cells
    /// also lose their empty paragraphs at the start and end.
    /// </summary>
    public static string? MoveOut(string hwpx, string workDirectory, bool trimCells = false)
    {
        var replaced = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        try
        {
            using var zip = ZipFile.OpenRead(hwpx);
            var sections = zip.Entries.Where(e => e.FullName.StartsWith("Contents/section", StringComparison.OrdinalIgnoreCase)
                                                  && e.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)).ToList();
            var xml = new BoundedXml();
            foreach (var section in sections)
            {
                if (section.Length > BoundedXml.MaxPartBytes)
                    return null;
                var document = xml.Load(section, LoadOptions.PreserveWhitespace);
                // Both run: no short-circuit.
                if (!(MoveCaptions(document) | (trimCells && TrimCells(document))))
                    continue;
                replaced[section.FullName] = Bytes(document);
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or XmlException)
        {
            return null;
        }
        if (replaced.Count == 0)
            return null;

        var copy = Path.Combine(EbookFiles.NewFolder(workDirectory, "unhwp-captions"), Path.GetFileName(hwpx));
        PackageRepacker.Repack(hwpx, copy, replaced);
        return copy;
    }

    /// <summary>
    /// Moves the caption of every floating picture that has text after it in the same paragraph, and the captions after a
    /// moved one, to keep their order. A caption without following text is left alone: Unhwp keeps it and the text before
    /// the picture.
    /// </summary>
    private static bool MoveCaptions(XDocument document)
    {
        var moved = false;
        var lastBlock = new Dictionary<XElement, XElement>();
        foreach (var caption in document.Descendants().Where(IsCaption).ToList())
        {
            var picture = caption.Parent!;
            var run = picture.Parent!;
            var paragraph = run.Parent;
            // The text can follow in the picture's own run or in a later one.
            var after = picture.ElementsAfterSelf().Concat(run.ElementsAfterSelf())
                .Any(e => e.DescendantsAndSelf().Any(HasText));
            var blocks = caption.Elements().FirstOrDefault(e => e.Name.LocalName == "subList")?.Elements()
                .Where(e => e.Name.LocalName is "p" or "tbl").ToList();
            if (paragraph?.Name.LocalName != "p" || blocks is not { Count: > 0 } || !after && !lastBlock.ContainsKey(paragraph))
                continue;
            var anchor = lastBlock.GetValueOrDefault(paragraph) ?? paragraph;
            foreach (var block in blocks)
            {
                block.Remove();
                anchor.AddAfterSelf(block);
                anchor = block;
            }
            lastBlock[paragraph] = anchor;
            caption.Remove();
            moved = true;
        }
        return moved;
    }

    /// <summary>Removes the empty paragraphs at the start and end of each table cell, keeping one in an empty cell.</summary>
    private static bool TrimCells(XDocument document)
    {
        var trimmed = false;
        foreach (var cell in document.Descendants().Where(e => e.Name.LocalName == "subList" && e.Parent?.Name.LocalName == "tc").ToList())
        {
            var paragraphs = cell.Elements().ToList();
            while (paragraphs.Count > 1 && IsEmptyParagraph(paragraphs[0]))
            {
                paragraphs[0].Remove();
                paragraphs.RemoveAt(0);
                trimmed = true;
            }
            while (paragraphs.Count > 1 && IsEmptyParagraph(paragraphs[^1]))
            {
                paragraphs[^1].Remove();
                paragraphs.RemoveAt(paragraphs.Count - 1);
                trimmed = true;
            }
        }
        return trimmed;
    }

    /// <summary>A paragraph with no text and nothing else in it, such as a table or a picture.</summary>
    private static bool IsEmptyParagraph(XElement element) =>
        element.Name.LocalName == "p"
        && element.Descendants().All(e => e.Name.LocalName is "run" or "t" or "linesegarray" or "lineseg")
        && string.IsNullOrWhiteSpace(element.Value);

    private static bool IsCaption(XElement element) =>
        element.Name.LocalName == "caption"
        && element.Parent?.Name.LocalName == "pic"
        && element.Parent.Parent?.Name.LocalName == "run";

    private static bool HasText(XElement element) =>
        element.Name.LocalName == "t" && !string.IsNullOrWhiteSpace(element.Value);

    private static byte[] Bytes(XDocument document)
    {
        using var output = new MemoryStream();
        var settings = new XmlWriterSettings { Encoding = new UTF8Encoding(false), NewLineHandling = NewLineHandling.None };
        using (var writer = XmlWriter.Create(output, settings))
            document.Save(writer);
        return output.ToArray();
    }
}
