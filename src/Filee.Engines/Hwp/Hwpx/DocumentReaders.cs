// The one place that knows how to read a file of some format into the document model (HDocument). The HWPX writer
// (HwpxConverter) and the DOCX writer (DocxWriterConverter) take their input formats from here, so a new reader is one
// line in BuiltIn and both writers (and every route through them) pick it up.

using System.Globalization;
using System.Text;
using Filee.Engines.Ebooks;
using Filee.Engines.Email;
using Filee.Engines.Hwp.Binary;
using Filee.Engines.Hwp.Hwpx.Doc;
using Filee.Engines.Hwp.Hwpx.Docx;
using Filee.Engines.Hwp.Hwpx.Markup;
using Filee.Engines.Hwp.Hwpx.Odt;
using Filee.Engines.Hwp.Hwpx.Pptx;
using Filee.Engines.Infrastructure;
using Filee.Engines.Odf;
using Filee.Engines.Odf.Draw;
using Filee.Engines.Ofd;
using Filee.Engines.Office;
using Filee.Engines.Office.Ppt;
using Filee.Engines.Office.Sheets;
using Filee.Engines.Pdf;
using Filee.Engines.Slides;
using Filee.Engines.Uyap;

namespace Filee.Engines.Hwp.Hwpx;

/// <summary>Registry of document readers: format id → reader.</summary>
internal static class DocumentReaders
{
    /// <summary>
    /// Readers built into Filee: (input file, folder for extracted pictures) → document. Office Open XML variants
    /// (macro-enabled files, templates, slide shows) share the reader of their family.
    /// </summary>
    private static readonly Dictionary<string, Func<string, string, HDocument>> BuiltIn = new(StringComparer.OrdinalIgnoreCase)
    {
        ["docx"] = DocxReader.Read,
        ["docm"] = DocxReader.Read,
        ["dotx"] = DocxReader.Read,
        ["dotm"] = DocxReader.Read,
        // Word 97–2003 (and WPS Office's .wps, the same format): written out as the DOCX package DocxReader reads.
        ["doc"] = DocReader.Read,
        ["dot"] = DocReader.Read,
        ["wps"] = DocReader.Read,
        ["odt"] = OdtReader.Read,
        // OpenDocument text templates are the package with another media type; a flat file is read as the package it
        // splits into (Odf/OdfVariants), beside the pictures.
        ["ott"] = OdtReader.Read,
        ["fodt"] = (path, media) => OdfVariants.Read(path, "fodt", MediaParent(media), package => OdtReader.Read(package, media)),
        // StarOffice / OpenOffice.org 1.x (#2057): read as the OpenDocument package their XML translates into (Odf/StarOfficeXml).
        ["sxw"] = (path, media) => OdfVariants.Read(path, "sxw", MediaParent(media), package => OdtReader.Read(package, media)),
        ["txt"] = (path, _) => TextDocument(File.ReadAllBytes(path)),
        ["rtf"] = RtfReader.Read,
        ["md"] = (path, media) => ReadMarkdown(path, media),
        ["xlsx"] = (path, media) => SheetDocument.Build(XlsxReader.Read(path), media),
        ["xlsm"] = (path, media) => SheetDocument.Build(XlsxReader.Read(path), media),
        ["xltx"] = (path, media) => SheetDocument.Build(XlsxReader.Read(path), media),
        [XlsbReader.Format] = (path, media) => SheetDocument.Build(XlsbReader.Read(path), media),
        ["csv"] = (path, media) => SheetDocument.Build(CsvFormat.Read(path), media),
        ["tsv"] = (path, media) => SheetDocument.Build(SpreadsheetConverter.Read(path, "tsv"), media),
        ["xls"] = (path, media) => SheetDocument.Build(SpreadsheetConverter.Read(path, "xls"), media),
        ["xlt"] = (path, media) => SheetDocument.Build(SpreadsheetConverter.Read(path, "xlt"), media),
        ["ods"] = (path, media) => SheetDocument.Build(SpreadsheetConverter.Read(path, "ods"), media),
        ["ots"] = (path, media) => SheetDocument.Build(SpreadsheetConverter.Read(path, "ots"), media),
        ["fods"] = (path, media) => SheetDocument.Build(SpreadsheetConverter.Read(path, "fods"), media),
        ["sxc"] = (path, media) => SheetDocument.Build(SpreadsheetConverter.Read(path, "sxc"), media),
        ["pptx"] = PptxReader.Read,
        ["pptm"] = PptxReader.Read,
        ["potx"] = PptxReader.Read,
        ["potm"] = PptxReader.Read,
        ["ppsx"] = PptxReader.Read,
        ["ppsm"] = PptxReader.Read,
        // PowerPoint 97–2003 (.ppt, .pps, .pot): written out as the PPTX package PptxReader reads.
        ["ppt"] = PptReader.Read,
        // OpenDocument presentations: each slide's text and pictures in reading order, a section per slide (SlideDeckText).
        ["odp"] = ReadSlides,
        ["otp"] = ReadSlides,
        ["fodp"] = ReadSlides,
        ["sxi"] = ReadSlides,
        ["pdf"] = PdfDocumentReader.Read,
        ["ofd"] = OfdReader.Read,
        // UYAP documents (Turkish courts); a .udf disc image is refused here and unpacks with Extract instead.
        [UyapReader.Format] = UyapReader.Read,
        ["hwpx"] = HwpxReader.Read,
        // HWP 5.0: its records become the HWPX package 한글 saves, read by HwpxReader (no rhwp needed).
        ["hwp"] = HwpReader.Read,
        ["html"] = HtmlReader.Read,
        ["mhtml"] = MhtmlArchive.ReadDocument, // the saved page with its pictures, sanitized like an e-mail
        ["epub"] = EpubReader.Read,
        ["kepub"] = EpubReader.Read, // a Kobo EPUB: its koboSpan markup is plain spans to the HTML reader
        ["mobi"] = MobiReader.Read,
        ["azw3"] = MobiReader.Read,
        ["azw"] = MobiReader.Read,
        ["prc"] = MobiReader.Read,
        ["fb2"] = Fb2Reader.Read,
        ["htmlz"] = ZippedText.ReadHtmlz,
        ["txtz"] = ZippedText.ReadTxtz,
        ["chm"] = ChmReader.Read,
        ["pdb"] = PdbReader.Read,
        ["pml"] = PmlReader.Read,
        ["tcr"] = TcrReader.Read,
        ["rb"] = RocketBookReader.Read,
        ["snb"] = SnbReader.Read,
        ["oeb"] = OebReader.Read,
        // Lightweight markup languages (Markup/), written by MarkupConverter.
        ["ipynb"] = NotebookReader.Read,
        ["opml"] = OpmlReader.Read,
        ["textile"] = TextileReader.Read,
        ["mediawiki"] = MediaWikiReader.Read,
        ["rst"] = RstReader.Read,
        ["org"] = OrgReader.Read,
        ["dbk"] = DocBookReader.Read,
        // Mind maps, read as an outline (Markup/MindMapReader).
        [MindMapReader.FreeMind] = MindMapReader.ReadFreeMind,
        [MindMapReader.XMind] = MindMapReader.ReadXMind,
        [MindMapReader.MindManager] = MindMapReader.ReadMindManager,
    };

    /// <summary>
    /// Formats read through Pandoc's JSON AST (PandocAstReader) when Pandoc is installed: format id → Pandoc reader.
    /// A built-in reader for the same format wins.
    /// </summary>
    private static readonly Dictionary<string, string> ThroughPandoc = new(StringComparer.OrdinalIgnoreCase)
    {
        ["rtf"] = "rtf",
        ["html"] = "html",
        ["rst"] = "rst",
        ["tex"] = "latex",
        ["org"] = "org",
        ["adoc"] = "asciidoc",
        ["typ"] = "typst",
        ["mediawiki"] = "mediawiki",
        ["dbk"] = "docbook",
        ["ipynb"] = "ipynb",
        ["textile"] = "textile",
        ["man"] = "man",
        ["opml"] = "opml",
    };

    /// <summary>
    /// Formats whose built-in reader doesn't read every file of the format: their edges are checked
    /// (<see cref="Filee.Core.Conversion.ConversionEdge.Checked"/>), so a Word 6.0 / 95, Microsoft Works or PowerPoint 95
    /// file takes LibreOffice when it is installed.
    /// </summary>
    public static bool Checked(string format) =>
        DocReader.Formats.Contains(format, StringComparer.OrdinalIgnoreCase) || string.Equals(format, PptReader.Format, StringComparison.OrdinalIgnoreCase);

    /// <summary>What the built-in reader of <paramref name="format"/> doesn't read in the file, or null.</summary>
    public static string? Unsupported(string path, string format) =>
        string.Equals(format, PptReader.Format, StringComparison.OrdinalIgnoreCase) ? PptReader.Unsupported(path)
        : Checked(format) ? DocReader.Unsupported(path) : null;

    /// <summary>Formats read without any optional engine.</summary>
    public static IEnumerable<string> BuiltInFormats => BuiltIn.Keys;

    /// <summary>
    /// Extra cost of reading a PDF: its text is rebuilt from positioned words, so a route that keeps the source's own
    /// structure wins (HWP → HWPX → DOCX rather than HWP → PDF → DOCX), while PDF files themselves still convert.
    /// </summary>
    public const int PdfPenalty = 6;

    /// <summary>Formats that need Pandoc (those without a built-in reader).</summary>
    public static IEnumerable<string> PandocFormats => ThroughPandoc.Keys.Where(f => !BuiltIn.ContainsKey(f));

    /// <summary>Every readable format; the Pandoc ones only when Pandoc is available.</summary>
    public static IEnumerable<string> Formats(bool pandoc) => pandoc ? BuiltInFormats.Concat(PandocFormats) : BuiltInFormats;

    /// <summary>True when <paramref name="format"/> can only be read with Pandoc.</summary>
    public static bool NeedsPandoc(string format) => !BuiltIn.ContainsKey(format) && ThroughPandoc.ContainsKey(format);

    /// <summary>Reads <paramref name="path"/> (of format <paramref name="format"/>) into the document model.</summary>
    /// <param name="workDirectory">Scratch folder of the job: extracted pictures go into a new folder inside it.</param>
    /// <param name="ocrLayer">A PDF's OCR layer is its text (<see cref="PdfDocumentReader.ReadWithOcrLayer"/>).</param>
    /// <param name="diagrams">Markdown's Mermaid flowcharts are drawn; off, they stay code (for markup that knows them too).</param>
    public static async Task<HDocument> ReadAsync(string path, string format, string workDirectory, CancellationToken cancellationToken,
        bool ocrLayer = false, bool diagrams = true)
    {
        var media = Path.Combine(workDirectory, $"media-{Guid.NewGuid():N}");
        if (!diagrams && format == "md")
            return await Task.Run(() => ReadMarkdown(path, diagramFolder: null), cancellationToken);
        if (ocrLayer && format == "pdf")
            return await Task.Run(() => PdfDocumentReader.ReadWithOcrLayer(path, media), cancellationToken);
        if (BuiltIn.TryGetValue(format, out var reader))
            return await Task.Run(() => reader(path, media), cancellationToken);
        if (ThroughPandoc.TryGetValue(format, out var pandocReader))
            return await ReadWithPandocAsync(path, pandocReader, workDirectory, media, cancellationToken);
        throw new NotSupportedException($"There is no document reader for {format.ToUpperInvariant()} files.");
    }

    /// <summary>The job's scratch folder the media folder is in, for files a reader makes on the way.</summary>
    private static string MediaParent(string mediaFolder) => Path.GetDirectoryName(Path.GetFullPath(mediaFolder)) ?? Path.GetTempPath();

    private static HDocument ReadMarkdown(string path, string? diagramFolder) =>
        MarkdownReader.Read(DecodeText(File.ReadAllBytes(path)), Path.GetDirectoryName(Path.GetFullPath(path))!, null, null, diagramFolder: diagramFolder);

    private static HDocument ReadSlides(string path, string mediaFolder) => SlideDeckText.Build(OdfDrawReader.Read(path), mediaFolder);

    // ───────────────────────── Pandoc ─────────────────────────

    private static async Task<HDocument> ReadWithPandocAsync(string path, string pandocReader, string workDirectory, string media, CancellationToken cancellationToken)
    {
        var pandoc = PandocConverter.Locate() ?? throw new InvalidOperationException("Pandoc was not found.");
        var input = Path.GetFullPath(path);
        var ast = await PandocConverter.ReadAstAsync(pandoc, input, pandocReader, media, workDirectory, cancellationToken);
        var inputFolder = Path.GetDirectoryName(input)!;
        return PandocAstReader.Read(ast, target => PandocConverter.Picture(target, inputFolder, media));
    }

    // ───────────────────────── Plain text ─────────────────────────

    /// <summary>Plain text: one paragraph per line, text kept verbatim.</summary>
    internal static HDocument TextDocument(byte[] bytes)
    {
        var section = new HSection();
        foreach (var line in DecodeText(bytes).Replace("\r\n", "\n").Split('\n'))
        {
            var paragraph = new HParagraph();
            if (line.Length > 0)
                paragraph.Inlines.Add(new HText(line, default));
            section.Blocks.Add(paragraph);
        }
        var document = new HDocument();
        document.Sections.Add(section);
        return document;
    }

    /// <summary>
    /// Text in whatever encoding its PC used, the way subtitles are read (<see cref="Subtitles.SubtitleEncoding"/>): by
    /// its byte order mark, as UTF-8 when it is valid UTF-8, as CP949 when the bytes look Korean or, on Korean Windows,
    /// are valid CP949; else in the PC's own code page (GBK on Chinese Windows, #491; Shift-JIS on Japanese; Windows-1252
    /// on Western). A <c>charset=</c> in the text is content here, not the file's encoding, so it isn't followed.
    /// </summary>
    internal static string DecodeText(byte[] bytes) => DecodeText(bytes, CultureInfo.CurrentCulture.TextInfo.ANSICodePage);

    /// <summary><see cref="DecodeText(byte[])"/> with the PC's ANSI code page given (for tests).</summary>
    internal static string DecodeText(byte[] bytes, int ansiCodePage) =>
        Subtitles.SubtitleEncoding.Decode(bytes, ansiCodePage, declaredCharset: false);
}
