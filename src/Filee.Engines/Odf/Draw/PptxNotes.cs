// The speaker notes of a PowerPoint slide as text, for a deck written as another one (PptxSlideReader, editable): the
// paragraphs of its notes slide's body placeholder, a line break starting a new paragraph. The text of all slides'
// notes together is capped at the part limit in characters.

using System.Text;
using System.Xml.Linq;
using Filee.Engines.Documents;
using Filee.Engines.Slides;

namespace Filee.Engines.Odf.Draw;

internal static class PptxNotes
{
    private static readonly XNamespace P = "http://schemas.openxmlformats.org/presentationml/2006/main";
    private static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";

    /// <summary>The paragraphs of the notes of slide part <paramref name="slidePart"/>; empty for a slide without notes.</summary>
    /// <param name="characters">Characters of notes read so far, counted on.</param>
    public static IReadOnlyList<string> Read(SlidePackage package, string slidePart, ref long characters)
    {
        var lines = new List<string>();
        if (package.Part(package.TargetOfType(slidePart, "/notesSlide")) is not { } notes)
            return lines;
        foreach (var shape in notes.Descendants(P + "sp"))
        {
            var placeholder = shape.Element(P + "nvSpPr")?.Element(P + "nvPr")?.Element(P + "ph");
            if ((string?)placeholder?.Attribute("type") != "body")
                continue;
            foreach (var paragraph in shape.Element(P + "txBody")?.Elements(A + "p") ?? [])
            {
                var line = new StringBuilder();
                foreach (var run in paragraph.Elements())
                {
                    if (run.Name == A + "br")
                    {
                        lines.Add(line.ToString());
                        line.Clear();
                    }
                    else if (run.Name == A + "r" || run.Name == A + "fld")
                    {
                        line.Append(run.Element(A + "t")?.Value);
                    }
                }
                lines.Add(line.ToString());
                characters += line.Length;
                if (characters > package.Limits.MaxPartBytes)
                    throw DocumentLimits.TooLarge($"The presentation's notes are longer than {DocumentLimits.Count(package.Limits.MaxPartBytes)} characters.");
            }
        }
        // Empty lines at the end are PowerPoint's empty paragraph after the text.
        while (lines.Count > 0 && lines[^1].Length == 0)
            lines.RemoveAt(lines.Count - 1);
        return lines;
    }
}
