// A .mermaid file as a document: rendered to a PNG picture in the job's media folder and placed in the HDocument, so
// mermaid reaches HWPX, DOCX, HTML, EPUB, TXT and Markdown through the document writers.

using Filee.Engines.Vector.Mermaid;

namespace Filee.Engines.Hwp.Hwpx;

internal static class MermaidDocumentReader
{
    public static HDocument Read(string path, string media)
    {
        Directory.CreateDirectory(media);
        var png = Path.Combine(media, "mermaid.png");
        MermaidEngine.WritePng(MermaidParser.ReadText(path), png);
        var paragraph = new HParagraph();
        paragraph.Inlines.Add(new HImage(png));
        var section = new HSection();
        section.Blocks.Add(paragraph);
        var document = new HDocument();
        document.Sections.Add(section);
        return document;
    }
}
