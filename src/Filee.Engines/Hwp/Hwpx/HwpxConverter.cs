// Anything → HWPX without Hancom Office: a reader from DocumentReaders turns the source into the HWPX document model
// and HwpxWriter writes the OWPML package.
//  * DOCX (and DOCM / DOTX / DOTM) is read directly (Docx/DocxReader), keeping page setup, headers/footers, columns,
//    text boxes and formatting.
//  * TXT needs no reader: one paragraph per line. Markdown is parsed with Markdig (MarkdownReader).
//  * XLSX / XLSM / XLTX and CSV are read directly (Office/Sheets); every sheet becomes a table (SheetDocument).
//  * PPTX / PPTM / POTX / POTM / PPSX / PPSM are read directly (Pptx/PptxReader): one page per slide.
//  * PDF is read with PdfPig (Pdf/PdfDocumentReader): text in reading order, headings, ruled tables, pictures, scans
//    as images.
//  * HTML (HtmlReader, AngleSharp), EPUB, MOBI / AZW3, FB2, HTMLZ and TXTZ (Ebooks) and HWPX (HwpxReader) are read
//    directly.
//  * ODT is read directly (Odt/OdtReader), keeping page layouts, headers/footers, styles, lists and tables.
//  * DOC (Word 97–2003, and WPS Office's .wps) is written out as the DOCX package Word saves and read by DocxReader
//    (Doc/DocToDocx).
//  * HWP 5.0 needs no model: its records are written out as the HWPX package 한글 saves (Hwp/Binary/HwpToHwpx).
//  * HWPX → HWP 5.0 is the inverse: the package written out as the records 한글 saves (Hwp/Binary/HwpxToHwp), so
//    anything → HWP is anything → HWPX → HWP.
//  * The markup languages Filee owns (Markup/: Jupyter notebooks and the others MarkupConverter writes) are read
//    directly.
//  * reStructuredText and LaTeX are parsed by Pandoc (optional engine) into its JSON AST.

using Filee.Core.Conversion;
using Filee.Engines.Hwp.Binary;
using Filee.Engines.Infrastructure;
using Filee.Engines.Office;
using Microsoft.Extensions.Logging;

namespace Filee.Engines.Hwp.Hwpx;

/// <summary>Writes HWPX files with the built-in OWPML writer.</summary>
/// <param name="logger">Names the pictures that can't be decoded (EMF outside Windows) and became grey boxes.</param>
public sealed class HwpxConverter(ILogger? logger = null) : IConverter, ICapabilityCheck
{
    private bool? _pandoc;

    public string Id => "hwpx-writer";
    public string DisplayName => "HWPX writer (built-in)";
    public int MaxParallelism => 0;

    public IReadOnlyList<ConversionEdge> Edges =>
        DocumentReaders.Formats(_pandoc ?? PandocConverter.Locate() is not null)
            .Where(from => from != "hwpx") // HWPX is read only to write other formats (DOCX, HTML, EPUB, ...)
            .Select(from => new ConversionEdge(from, "hwpx", from switch
            {
                "pdf" => 10 + DocumentReaders.PdfPenalty,
                // HWP's records written out as the package 한글 saves (Hwp/Binary), ranked above rhwp's export-hwpx.
                "hwp" => HwpCost,
                _ => 10,
            }, Checked: DocumentReaders.Checked(from)))
            // HWPX → HWP: the package written out as the records 한글 saves (Hwp/Binary/HwpxToHwp); anything → HWP
            // goes through HWPX.
            .Append(new ConversionEdge("hwpx", "hwp", HwpCost))
            .ToList();

    /// <summary>A Word 6.0 / 95 or Works file with a .doc or .wps name, which the DOC reader doesn't read.</summary>
    public string? FirstUnsupported(string sourcePath, string sourceFormat) => DocumentReaders.Unsupported(sourcePath, sourceFormat);

    /// <summary>
    /// HWP ↔ HWPX: Filee's own HWP reader and writer rather than rhwp. Routes add the engine's place in the default order
    /// (rhwp 3, this writer 8), so an edge must cost less than rhwp's 10 by more than that: 4 + 8 against 10 + 3. Anything
    /// → HWP then costs 10 + 8 + 4 + 8 = 30 against rhwp's 10 + 8 + 10 + 3 = 31.
    /// </summary>
    internal const int HwpCost = 4;

    public EngineStatus GetStatus()
    {
        var pandoc = PandocConverter.Locate();
        _pandoc = pandoc is not null;
        var builtIn = string.Join(", ", DocumentReaders.BuiltInFormats.Select(f => f.ToUpperInvariant()));
        var withPandoc = string.Join(", ", DocumentReaders.PandocFormats.Select(f => f.ToUpperInvariant()));
        return EngineStatus.Available(pandoc is null
            ? $"{builtIn} → HWPX; HWPX → HWP. {withPandoc} need Pandoc."
            : $"{builtIn}; {withPandoc} with Pandoc ({pandoc}); HWPX → HWP", EngineVersions.BuiltIn);
    }

    public async Task<IReadOnlyList<string>> ConvertAsync(ConversionStep step, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        progress?.Report(0.1);
        if (step.To == "hwp")
        {
            // The records straight from the package: HWPX → HWP keeps what the model can't hold, as HWP → HWPX does.
            var hwp = step.Output.Allocate("hwp");
            if (hwp is null)
                return [];
            await Task.Run(() => HwpxToHwp.Write(step.InputPath, hwp), cancellationToken);
            progress?.Report(1);
            return [hwp];
        }
        if (step.From == "hwp")
        {
            // The package straight from the records, without the model in between (it keeps what the model can't hold).
            var package = step.Output.Allocate("hwpx");
            if (package is null)
                return [];
            await Task.Run(() => HwpReader.ToHwpx(step.InputPath, package), cancellationToken);
            progress?.Report(1);
            return [package];
        }
        var document = await DocumentReaders.ReadAsync(step.InputPath, step.From, step.WorkDirectory, cancellationToken,
            ocrLayer: step.Preset.Pdf.Ocr);
        progress?.Report(0.6);

        var output = step.Output.Allocate("hwpx");
        if (output is null)
            return [];
        var rhwpPdf = step.NextConverterId == "rhwp" && step.Preset.TargetFormat == "pdf"
            && step.From is "docx" or "docm" or "dotx" or "dotm";
        HwpxWriter.Write(document, output, rhwpPdf: rhwpPdf, cancellationToken: cancellationToken, logger: logger);
        progress?.Report(1);
        return [output];
    }

    /// <summary>Plain text: one paragraph per line (see <see cref="DocumentReaders.TextDocument"/>).</summary>
    internal static HDocument TextDocument(byte[] bytes) => DocumentReaders.TextDocument(bytes);

    /// <summary>Text in the encoding its PC used (see <see cref="DocumentReaders.DecodeText(byte[])"/>).</summary>
    internal static string DecodeText(byte[] bytes) => DocumentReaders.DecodeText(bytes);
}
