// HWPX keeps some paragraphs inside another one: the caption of a picture (issue #2081) or another object, a text box, a
// footnote or endnote, a page header or footer, a hidden comment, a memo. Unhwp stops reading the outer paragraph at the
// first nested </hp:p>, so the text after it is lost: page headers and footers sit in the first paragraph of their
// section, so a document with a footer lost its title. Before Unhwp parses the file, captions, text boxes and notes move
// after their paragraph, which keeps the text on both sides of them, as it does when Filee reads the document itself;
// "[1]" stays where a note was, as in Filee's other text outputs. Page headers and footers, comments and memos aren't
// part of the text and are left out.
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

/// <summary>Takes captions, text boxes, notes and page headers out of the paragraph Unhwp would stop reading at them.</summary>
internal static class UnhwpCaptions
{
    /// <summary>
    /// A copy of the package at <paramref name="hwpx"/> in a new folder of <paramref name="workDirectory"/> whose
    /// captions, text boxes and notes follow their paragraph, without page headers and footers; null when there is
    /// nothing to move or leave out, or the file is not a package Filee can read this way (Unhwp then reads it as it
    /// is). With <paramref name="trimCells"/>, table cells also lose their empty paragraphs at the start and end. In
    /// rhwp's copy of an HWP (<paramref name="fromHwp"/>) page headers stay and notes get no number, since its text has
    /// to match what Unhwp reads in the HWP itself.
    /// </summary>
    public static string? MoveOut(string hwpx, string workDirectory, bool trimCells = false, bool fromHwp = false)
    {
        var replaced = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        try
        {
            using var zip = ZipFile.OpenRead(hwpx);
            var sections = zip.Entries.Where(e => e.FullName.StartsWith("Contents/section", StringComparison.OrdinalIgnoreCase)
                                                  && e.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)).ToList();
            var xml = new BoundedXml();
            var notes = 0;
            foreach (var section in sections)
            {
                if (section.Length > BoundedXml.MaxPartBytes)
                    return null;
                var document = xml.Load(section, LoadOptions.PreserveWhitespace);
                // All run: no short-circuit.
                if (!((!fromHwp && RemoveSideText(document)) | MoveNested(document, !fromHwp, ref notes) | (trimCells && TrimCells(document))))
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

    /// <summary>Removes the text of page headers and footers, hidden comments and memos.</summary>
    private static bool RemoveSideText(XDocument document)
    {
        var lists = document.Descendants().Where(e => e.Name.LocalName == "subList"
            && e.Parent?.Name.LocalName is "header" or "footer" or "hiddenComment" or "fieldBegin").ToList();
        lists.Remove();
        return lists.Count > 0;
    }

    /// <summary>
    /// Moves every note, every text box with text beside it and every caption with text after it behind their paragraph,
    /// and what comes after a moved one, to keep their order. The others are left alone: Unhwp keeps them and the text
    /// before them. <paramref name="notes"/> counts the notes of the document, which get their number with
    /// <paramref name="numberNotes"/>.
    /// </summary>
    private static bool MoveNested(XDocument document, bool numberNotes, ref int notes)
    {
        var moved = false;
        var lastBlock = new Dictionary<XElement, XElement>();
        foreach (var nested in document.Descendants().Where(e => IsCaption(e) || IsTextBox(e) || IsNote(e)).ToList())
        {
            var run = nested.Ancestors().FirstOrDefault(e => e.Name.LocalName == "run");
            var paragraph = run?.Parent;
            var blocks = nested.Elements().FirstOrDefault(e => e.Name.LocalName == "subList")?.Elements()
                .Where(e => e.Name.LocalName is "p" or "tbl").ToList();
            if (run is null || paragraph?.Name.LocalName != "p" || blocks is not { Count: > 0 })
                continue;
            // The run's own element: the picture, the control with the note, or the group the text box is in.
            var element = nested.AncestorsAndSelf().First(e => e.Parent == run);
            if (!IsNote(nested))
            {
                var beside = IsTextBox(nested) ? HasTextBeside(paragraph) : HasTextAfter(element, run);
                if (!beside && !lastBlock.ContainsKey(paragraph))
                    continue;
            }
            else if (numberNotes)
            {
                MarkNote(element, blocks[0], ++notes);
            }
            // Behind the blocks moved here before, and behind what moved out of those.
            var anchor = paragraph;
            while (lastBlock.TryGetValue(anchor, out var last))
                anchor = last;
            foreach (var block in blocks)
            {
                block.Remove();
                anchor.AddAfterSelf(block);
                anchor = block;
            }
            lastBlock[paragraph] = anchor;
            nested.Remove();
            moved = true;
        }
        return moved;
    }

    /// <summary>Writes "[1]" before the note's control and before the note's text.</summary>
    private static void MarkNote(XElement control, XElement block, int number)
    {
        var text = control.Name.Namespace + "t";
        control.AddBeforeSelf(new XElement(text, $"[{number}]"));
        // 한글 starts a note with its number, which Unhwp skips, and a space.
        block.Elements().FirstOrDefault(e => e.Name.LocalName == "run")
            ?.AddFirst(new XElement(text, block.Value.StartsWith(' ') ? $"[{number}]" : $"[{number}] "));
    }

    /// <summary>Whether the paragraph has text of its own: Unhwp joins it to a text box after it and loses it after one.</summary>
    private static bool HasTextBeside(XElement paragraph) => paragraph.Elements().Elements().Any(HasText);

    /// <summary>Whether text follows, in the element's own run or in a later one.</summary>
    private static bool HasTextAfter(XElement element, XElement run) =>
        element.ElementsAfterSelf().Concat(run.ElementsAfterSelf()).Any(e => e.DescendantsAndSelf().Any(HasText));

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

    /// <summary>The caption of a drawing object; Unhwp reads on after a table, which has its own paragraphs.</summary>
    private static bool IsCaption(XElement element) =>
        element.Name.LocalName == "caption" && element.Parent?.Name.LocalName != "tbl";

    private static bool IsTextBox(XElement element) => element.Name.LocalName == "drawText";

    private static bool IsNote(XElement element) => element.Name.LocalName is "footNote" or "endNote";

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
