// Filee's own document renderer as an engine (id "layout", "Filee renderer"): HWPX, HWP (through the HWPX package its
// records become, Hwp/Binary) and the documents Filee reads into its document model (Word, ODT, RTF, text, Markdown,
// HTML, e-books, CSV / TSV tables, and Pandoc's formats when Pandoc is there) → PDF in one step, read, laid out and
// written in-process. The default document → PDF engine; turned off in Settings → Engines, the engine is unavailable and
// those files go through the HWPX writer and rhwp again.
// Slide decks (SlideFormats: PPTX, PPTM, POTX, POTM, PPSX, PPT through the PPTX package it translates to, and ODP,
// OTP, FODP through OdfDrawReader) → PDF, PNG and JPG go through Filee's slide renderer (Slides/): a page or a picture
// per slide. Spreadsheets (sheet print), other presentations and PDF keep their own routes.
//
// Settings → Engines → "When LibreOffice is installed" still holds: with LibreOffice there and chosen for Word documents,
// presentations or spreadsheets, the engine leaves those files to it (its edge would win on cost otherwise).
//
// Its edges are Checked: before a file is converted, FirstUnsupported looks through it for what the layout engine
// doesn't draw yet (OLE objects other than a Word equation (MathType, Equation.3) with its picture, an HWP / HWPX object with a picture or a DrawingML chart part ChartReader
// draws, charts other than the DrawingML ones ChartReader draws, form controls it doesn't draw
// (ActiveX controls, ODF form controls, 한글's list boxes and scroll bars), SmartArt without the drawing Word saves with
// it), and such a file takes the route
// it would take without the engine (JobQueue). An HWP is looked through as the HWPX package it becomes; a deck by
// SlideCapabilities (charts, effects, ...). Pictures of document pages go on from the PDF through PDFium, which applies
// the image options; pictures of slides are drawn directly, with the image options applied here.
//
// A document the engine converts anyway (no other route, or the user's choice) says what it left out: the readers count
// what they meet that the engine can't draw (HDocument.LeftOut: charts, embedded objects drawn from their saved
// pictures or left out, vertical text, ...) and the file's result names each kind once, with LibreOffice to install
// when it would draw a Word or OpenDocument file faithfully (LeftOutNotice). A deck says the same from what the slide
// readers met (SlideDeck.LeftOut: charts, objects drawn from their pictures, effects, ...).

using System.Text;
using System.Text.RegularExpressions;
using Filee.Core.Conversion;
using Filee.Engines.Documents;
using Filee.Engines.Hwp.Binary;
using Filee.Engines.Hwp.Hwpx;
using Filee.Engines.Hwp.Hwpx.Doc;
using Filee.Engines.Infrastructure;
using Filee.Engines.Magick;
using Filee.Engines.Office;
using Filee.Engines.Slides;
using ImageMagick;

namespace Filee.Engines.Typesetting;

/// <summary>Lays documents out with Filee's layout engine and writes them as PDF.</summary>
public sealed partial class FileeRendererConverter : IConverter, ICapabilityCheck, IImageTransformer
{
    /// <summary>
    /// Below rhwp's HWPX → PDF (10) even with the most an engine left out of the priority list adds (9), so it wins
    /// wherever it is on.
    /// </summary>
    private const int Cost = 1;

    /// <summary>Package parts read for the check at most, against a file built to make the check slow.</summary>
    private const long MaxScannedBytes = 64 * 1024 * 1024;

    /// <summary>
    /// Built-in readers of documents (not of workbooks, which sheet print takes, slides, or PDF). CSV and TSV have no
    /// page setup for sheet print and are laid out as one table each. Not OFD, whose pages the drawing engine draws as they are.
    /// </summary>
    private static readonly string[] Documents =
    [
        "hwpx", "hwp", "docx", "docm", "dotx", "dotm", "doc", "dot", "wps", "odt", "ott", "fodt", "sxw", "rtf", "txt", "md", "html", "mhtml",
        "epub", "kepub", "mobi", "azw3", "azw", "prc", "fb2", "htmlz", "txtz", "chm", "pdb", "pml", "tcr", "rb", "snb", "oeb",
        "ipynb", "opml", "textile", "mediawiki", "rst", "org", "dbk", "csv", "tsv", "udf", "mm", "xmind", "mmap",
    ];

    /// <summary>
    /// Word processor files left to LibreOffice when Settings → Engines chooses it for Word documents: the ones its chosen
    /// edge reads (10 + 9, which loses to this engine's 1 + 9), the OpenDocument template and flat file among them. The
    /// variants (DOCM, DOTX, DOTM, DOT, WPS) stay: LibreOffice takes them only at its fallback cost, so without this
    /// engine they would go to the HWPX writer and rhwp instead.
    /// </summary>
    private static readonly string[] WordProcessor = ["docx", "doc", "odt", "ott", "fodt", "rtf"];

    /// <summary>
    /// Tables left to LibreOffice when Settings → Engines chooses it for spreadsheets, as XLSX goes to it. Not TSV, which
    /// LibreOffice doesn't take (it would go to the HWPX writer and rhwp).
    /// </summary>
    private static readonly string[] Tables = ["csv"];

    /// <summary>
    /// Decks → PDF and pictures. Cost 0: with the priority list's penalty it ties LibreOffice's chosen slides edge (0)
    /// at the bottom of the list, so the decks are left to LibreOffice while it is chosen for presentations.
    /// </summary>
    private static string[] Slides => SlideFormats.Decks;

    /// <summary>Pixels of one slide picture at most; a larger picture is drawn at a lower resolution.</summary>
    private const long MaxSlidePixels = 200_000_000;

    private static readonly HashSet<string> WordFormats = new(StringComparer.OrdinalIgnoreCase) { "docx", "docm", "dotx", "dotm" };

    private readonly Func<bool> _findLibreOffice;
    private bool? _pandoc;
    private bool? _libreOffice;

    /// <param name="libreOfficeInstalled">Whether LibreOffice is there (tests stand one in); <see cref="LibreOfficeConverter.Installed"/> by default.</param>
    public FileeRendererConverter(Func<bool>? libreOfficeInstalled = null) =>
        _findLibreOffice = libreOfficeInstalled ?? LibreOfficeConverter.Installed;

    public string Id => "layout";
    public string DisplayName => "Filee renderer";
    public int MaxParallelism => 0;

    /// <summary>
    /// None while it is turned off, so no planner, however it was made, routes through it. Without the formats the user
    /// chose LibreOffice for, while LibreOffice is there.
    /// </summary>
    public IReadOnlyList<ConversionEdge> Edges
    {
        get
        {
            if (!EngineEnvironment.FileeRenderer)
                return [];
            var libreOffice = _libreOffice ??= _findLibreOffice();
            var leftOut = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (libreOffice && EngineEnvironment.LibreOfficeForDocuments)
                leftOut.UnionWith(WordProcessor);
            if (libreOffice && EngineEnvironment.LibreOfficeForSheets)
                leftOut.UnionWith(Tables);
            if (libreOffice && EngineEnvironment.LibreOfficeForSlides)
                leftOut.UnionWith(Slides);
            return Documents.Where(DocumentReaders.BuiltInFormats.Contains)
                .Concat((_pandoc ??= PandocConverter.Locate() is not null) ? DocumentReaders.PandocFormats : [])
                .Where(from => !leftOut.Contains(from))
                .Select(from => new ConversionEdge(from, "pdf", Cost, Checked: true))
                .Concat(Slides.Where(from => !leftOut.Contains(from))
                    .SelectMany(from => SlideFormats.Targets.Select(to => new ConversionEdge(from, to, 0, Checked: true))))
                .ToList();
        }
    }

    /// <summary>Pictures of slides are drawn here, with the image options (turn, mirror, size) applied.</summary>
    public bool Transforms(string from, string to) => Slides.Contains(from) && to != "pdf";

    public EngineStatus GetStatus()
    {
        _pandoc = PandocConverter.Locate() is not null;
        _libreOffice = _findLibreOffice();
        return EngineEnvironment.FileeRenderer
            ? EngineStatus.Available("HWP, HWPX, Word, ODT, RTF, e-books, PPTX, PPT, ODP → PDF", EngineVersions.BuiltIn)
            : EngineStatus.Unavailable("engine.reason.preview_off");
    }

    /// <summary>
    /// The first thing in the file the layout engine doesn't draw yet, from the parts of an HWPX, Word or ODT package;
    /// other formats hold nothing it can't draw.
    /// </summary>
    public string? FirstUnsupported(string sourcePath, string sourceFormat)
    {
        if (Slides.Contains(sourceFormat))
            return SlideFormats.FirstUnsupported(sourcePath, sourceFormat);
        if (sourceFormat == "hwp")
            return HwpUnsupported(sourcePath);
        if (DocumentReaders.Checked(sourceFormat))
            return DocReader.Unsupported(sourcePath) ?? DocUnsupported(sourcePath);
        if (sourceFormat is "fodt" or "sxw")
            return SplitUnsupported(sourcePath, sourceFormat);
        var markers = sourceFormat == "hwpx" ? HwpxMarkers : sourceFormat is "odt" or "ott" ? OdtMarkers : WordFormats.Contains(sourceFormat) ? WordMarkers : null;
        if (markers is null)
            return null;
        // Parts are read through the document limits (counted as they unpack, whatever their headers claim); a package
        // that passes one is left to the reader, which refuses it with its reason.
        try
        {
            using var package = DocumentPackage.Open(sourcePath);
            long scanned = 0;
            var referencesCharts = false;
            List<string?>? charts = null;
            // SmartArt is drawn from the drawing part Word saves with each diagram's data part.
            var (smartArt, diagramData, diagramDrawings) = (false, 0, 0);
            foreach (var entry in package.Entries)
            {
                var name = entry.FullName;
                if (markers == WordMarkers && WordDiagramPart().Match(name) is { Success: true } diagram)
                {
                    if (diagram.Groups[1].Value.Equals("data", StringComparison.OrdinalIgnoreCase))
                        diagramData++;
                    else
                        diagramDrawings++;
                }
                if (!name.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) || (scanned += entry.Length) > MaxScannedBytes
                    || package.BytesRead > MaxScannedBytes)
                    continue;
                // A Word chart part: drawn when ChartReader draws it.
                if (markers == WordMarkers && WordChartPart().IsMatch(name))
                {
                    charts ??= [];
                    charts.Add(Charts.ChartReader.Read(package.LoadXml(entry, preserveWhitespace: false).Root, Filee.Engines.Slides.DrawingColors.FromTheme(null)).LeftOut);
                    continue;
                }
                using var reader = new StreamReader(package.Open(entry), Encoding.UTF8);
                var xml = reader.ReadToEnd();
                // An HWPX's OOXML chart parts (c:chart inside) are looked at through the hp:chart that names them.
                if (markers == HwpxMarkers && ChartSpaceRoot().IsMatch(xml))
                    continue;
                smartArt |= markers == WordMarkers && WordSmartArt().IsMatch(xml);
                foreach (var (pattern, feature) in markers)
                {
                    // ODT objects are drawn when each is a chart OdfChartReader draws, HWPX charts when ChartReader draws their part.
                    if (pattern.IsMatch(xml) && !(ReferenceEquals(pattern, OdtObject()) && OdtChartsOnly(package, xml))
                        && !(ReferenceEquals(pattern, HwpxOle()) && HwpxChartsOnly(package, xml))
                        && !(ReferenceEquals(pattern, WordOle()) && WordEquationsOnly(package, name, xml)))
                        return feature;
                }
                referencesCharts |= markers == WordMarkers && WordChart().IsMatch(xml);
            }
            if (smartArt && diagramDrawings < Math.Max(1, diagramData))
                return "SmartArt";
            // Charts are drawn when every chart part is one ChartReader draws.
            return referencesCharts && (charts is null || charts.Any(c => c is not null)) ? "OLE objects and charts" : null;
        }
        catch (Exception ex) when (ex is ConversionRefusedException or System.Xml.XmlException)
        {
            return null;
        }
    }

    /// <summary>
    /// Whether every embedded object of Word part <paramref name="part"/> is an equation (MathType, Word's old equation
    /// editor, WPS) with the picture Word draws of it.
    /// </summary>
    private static bool WordEquationsOnly(DocumentPackage package, string part, string xml)
    {
        var equations = WordObject().Matches(xml).Select(m => m.Value).Where(o => WordOle().IsMatch(o)).ToList();
        if (equations.Count == 0 || equations.Count != WordOle().Count(xml))
            return false;
        var slash = part.LastIndexOf('/') + 1;
        if (package.GetEntry($"{part[..slash]}_rels/{part[slash..]}.rels") is not { } entry || Loaded(package, entry) is not { } relationships)
            return false;
        var pictures = relationships.Elements().Where(r => (string?)r.Attribute("TargetMode") != "External")
            .Where(r => (string?)r.Attribute("Target") is { Length: > 0 } target
                        && package.GetEntry(target.StartsWith('/') ? target[1..] : part[..slash] + target) is not null)
            .Select(r => (string?)r.Attribute("Id")).ToHashSet();
        return equations.All(o => Hwp.Hwpx.Docx.DocxReader.IsEquation(WordOleProgram().Match(o) is { Success: true } program ? program.Groups[1].Value : null)
                                  && WordObjectPicture().Match(o) is { Success: true } picture && pictures.Contains(picture.Groups[1].Value));
    }

    /// <summary>An object's or chart's part; null when it isn't well-formed XML (the object is then not drawn).</summary>
    private static System.Xml.Linq.XElement? Loaded(DocumentPackage package, System.IO.Compression.ZipArchiveEntry entry)
    {
        try
        {
            return package.LoadXml(entry, preserveWhitespace: false).Root;
        }
        catch (System.Xml.XmlException)
        {
            return null;
        }
    }

    /// <summary>Objects checked in one ODT part at most; a part with more goes to LibreOffice.</summary>
    private const int MaxOdtObjects = 256;

    /// <summary>Whether every embedded object of ODT part <paramref name="xml"/> is a chart OdfChartReader draws.</summary>
    private static bool OdtChartsOnly(DocumentPackage package, string xml)
    {
        var objects = OdtObjectHref().Matches(xml);
        if (objects.Count == 0 || objects.Count != OdtObject().Count(xml) || objects.Count > MaxOdtObjects)
            return false;
        foreach (Match match in objects)
        {
            var folder = System.Net.WebUtility.HtmlDecode(match.Groups[1].Value).Trim();
            if (folder.StartsWith("./", StringComparison.Ordinal))
                folder = folder[2..];
            folder = folder.TrimEnd('/');
            if (folder.Length == 0 || folder.Contains("..", StringComparison.Ordinal) || package.GetEntry(folder + "/content.xml") is not { } content)
                return false;
            var styles = package.GetEntry(folder + "/styles.xml") is { } entry ? Loaded(package, entry) : null;
            if (Charts.OdfChartReader.Read(Loaded(package, content), styles).Chart is null)
                return false;
        }
        return true;
    }

    /// <summary>
    /// Whether every object HwpxOle finds in HWPX part <paramref name="xml"/> is one the renderer draws: an hp:chart whose
    /// chart part ChartReader draws, or an hp:ole whose BinData object has a picture or a DrawingML chart part
    /// ChartReader draws (Binary/OlePreview.cs; the HWPX reader draws it as that chart or picture). An OLE object in an
    /// hp:default branch (the fallback 한글 writes after a chart) doesn't count.
    /// </summary>
    private static bool HwpxChartsOnly(DocumentPackage package, string xml)
    {
        var text = HwpxDefaultBranch().Replace(xml, "");
        var charts = HwpxChartRef().Matches(text);
        var objects = HwpxOleRef().Matches(text);
        var count = charts.Count + objects.Count;
        if (count == 0 || count != HwpxOle().Count(text) || count > MaxOdtObjects)
            return false;
        foreach (Match match in charts)
        {
            var part = System.Net.WebUtility.HtmlDecode(match.Groups[1].Value).Trim().TrimStart('/');
            if (part.Length == 0 || part.Contains("..", StringComparison.Ordinal) || package.GetEntry(part) is not { } entry
                || Charts.ChartReader.Read(Loaded(package, entry), Filee.Engines.Slides.DrawingColors.FromTheme(null)).Chart is null)
                return false;
        }
        if (objects.Count == 0)
            return true;
        var items = HwpxBinaryItems(package);
        foreach (Match match in objects)
        {
            if (!HwpxObjectDrawn(package, items, System.Net.WebUtility.HtmlDecode(match.Groups[1].Value).Trim()))
                return false;
        }
        return true;
    }

    /// <summary>The BinData items of an HWPX's manifest (Contents/content.hpf opf:item id → href).</summary>
    private static Dictionary<string, string> HwpxBinaryItems(DocumentPackage package)
    {
        var items = new Dictionary<string, string>(StringComparer.Ordinal);
        if (package.GetEntry("Contents/content.hpf") is not { } manifest || manifest.Length > MaxScannedBytes)
            return items;
        using var reader = new StreamReader(package.Open(manifest), Encoding.UTF8);
        foreach (Match item in HwpxManifestItem().Matches(reader.ReadToEnd()))
            items.TryAdd(System.Net.WebUtility.HtmlDecode(item.Groups[1].Value), System.Net.WebUtility.HtmlDecode(item.Groups[2].Value));
        return items;
    }

    /// <summary>
    /// Whether the renderer draws the OLE object of BinData item <paramref name="id"/>: its compound file holds a picture
    /// or a DrawingML chart part ChartReader draws. A missing, too large or damaged object isn't drawn.
    /// </summary>
    private static bool HwpxObjectDrawn(DocumentPackage package, Dictionary<string, string> items, string id)
    {
        if (id.Length == 0)
            return false;
        // As the HWPX reader finds it: the manifest's path, else 한글's naming (BinData/<id>.<ext>).
        var entry = items.TryGetValue(id, out var href) && !href.Contains("..", StringComparison.Ordinal) ? package.GetEntry(href.TrimStart('/')) : null;
        entry ??= package.Entries.FirstOrDefault(e => e.FullName.StartsWith("BinData/", StringComparison.OrdinalIgnoreCase)
                                                      && string.Equals(Path.GetFileNameWithoutExtension(e.Name), id, StringComparison.OrdinalIgnoreCase));
        if (entry is null || package.ReadBytes(entry, DocumentLimits.Default.MaxPartBytes) is not { } bytes)
            return false;
        var folder = Path.Combine(Path.GetTempPath(), $"filee-check-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(folder);
            var ole = Path.Combine(folder, "object.ole");
            File.WriteAllBytes(ole, bytes);
            var content = Hwp.Binary.OlePreview.Read(ole, Path.Combine(folder, "preview"));
            if (content.ChartPart is { } chart)
            {
                try
                {
                    var root = Infrastructure.BoundedXml.Bytes(chart, "OOXMLChartContents", System.Xml.Linq.LoadOptions.None).Root;
                    if (Charts.ChartReader.Read(root, Filee.Engines.Slides.DrawingColors.FromTheme(null)).Chart is not null)
                        return true;
                }
                catch (Exception ex) when (ex is System.Xml.XmlException or InvalidDataException)
                {
                    // Not a chart part ChartReader reads: its picture stands in, as in the reader.
                }
            }
            return content.Preview is not null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return false;
        }
        finally
        {
            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A temporary file left behind is cleaned up with the rest of the temp folder.
            }
        }
    }

    /// <summary>
    /// An HWP looked through as the HWPX package its records become. A file the HWP reader refuses (password, damage)
    /// passes: the conversion then stops with the reader's message.
    /// </summary>
    private string? HwpUnsupported(string sourcePath)
    {
        var hwpx = Path.Combine(Path.GetTempPath(), $"filee-check-{Guid.NewGuid():N}.hwpx");
        try
        {
            HwpReader.ToHwpx(sourcePath, hwpx);
            return FirstUnsupported(hwpx, "hwpx");
        }
        catch (Exception ex) when (ex is InvalidDataException or ConversionRefusedException)
        {
            return null;
        }
        finally
        {
            File.Delete(hwpx);
        }
    }

    /// <summary>
    /// A flat OpenDocument text or an OpenOffice.org 1.x one looked through as the ODT package it is read as (as an HWP
    /// is, above).
    /// </summary>
    private string? SplitUnsupported(string sourcePath, string sourceFormat)
    {
        try
        {
            return Odf.OdfVariants.Read(sourcePath, sourceFormat, Path.GetTempPath(), package => FirstUnsupported(package, "odt"));
        }
        catch (Exception ex) when (ex is InvalidDataException or ConversionRefusedException)
        {
            return null;
        }
    }

    /// <summary>A Word 97–2003 document looked through as the DOCX package it becomes (as an HWP is, above).</summary>
    private string? DocUnsupported(string sourcePath)
    {
        var docx = Path.Combine(Path.GetTempPath(), $"filee-check-{Guid.NewGuid():N}.docx");
        try
        {
            DocReader.ToDocx(sourcePath, docx);
            return FirstUnsupported(docx, "docx");
        }
        catch (Exception ex) when (ex is InvalidDataException or ConversionRefusedException)
        {
            return null;
        }
        finally
        {
            File.Delete(docx);
        }
    }

    private static readonly (Regex Pattern, string Feature)[] HwpxMarkers =
    [
        (HwpxOle(), "OLE objects and charts"),
        (HwpxFormControl(), "form controls"),
        (HwpxVideo(), "videos"),
    ];

    private static readonly (Regex Pattern, string Feature)[] WordMarkers =
    [
        (WordOle(), "OLE objects and charts"),
        (WordControl(), "form controls"),
    ];

    private static readonly (Regex Pattern, string Feature)[] OdtMarkers =
    [
        (OdtObject(), "OLE objects and charts"),
        (OdtFormControl(), "form controls"),
    ];

    public async Task<IReadOnlyList<string>> ConvertAsync(ConversionStep step, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        if (DocumentFonts.Missing(step.OriginalSourcePath ?? step.InputPath) is [_, ..] missing)
            step.MissingFonts?.Invoke(missing);
        using var fonts = SystemFonts.Hold();
        if (Slides.Contains(step.From))
            return await ConvertSlidesAsync(step, progress, cancellationToken);
        HDocument document;
        StyleResolver? styles = null;
        if (step.From == "hwpx")
        {
            var media = Path.Combine(step.WorkDirectory, $"media-{Guid.NewGuid():N}");
            document = await Task.Run(() => HwpxReader.ReadForLayout(step.InputPath, media), cancellationToken);
        }
        else if (step.From == "hwp")
        {
            var media = Path.Combine(step.WorkDirectory, $"media-{Guid.NewGuid():N}");
            document = await Task.Run(() => HwpReader.ReadForLayout(step.InputPath, media), cancellationToken);
        }
        else
        {
            document = await DocumentReaders.ReadAsync(step.InputPath, step.From, step.WorkDirectory, cancellationToken);
            styles = StyleResolver.FromTemplate();
        }
        progress?.Report(0.2);

        // Reading takes the first fifth; pages written the rest.
        var pages = progress is null ? null : new Progress<double>(p => progress.Report(0.2 + 0.8 * p));
        var pdf = await Task.Run(() => FileeRenderer.ToPdf(document, cancellationToken, styles: styles, progress: pages,
            pdfA: step.Preset.Document.PdfA), cancellationToken);
        var target = step.Output.Allocate("pdf");
        if (target is null)
            return [];
        await File.WriteAllBytesAsync(target, pdf, cancellationToken);
        if (LeftOutNotice(document, step.From) is { } leftOut)
            step.LeftOut?.Invoke(leftOut);
        progress?.Report(1);
        return [target];
    }

    /// <summary>Formats whose files no optional engine draws better: LibreOffice doesn't read HWPX, nor HWP faithfully.</summary>
    private static readonly HashSet<string> HangulFormats = new(StringComparer.OrdinalIgnoreCase) { "hwp", "hwpx" };

    /// <summary>
    /// What the readers met in <paramref name="document"/> that this engine draws only approximately or leaves out, as
    /// the file's note: each kind once with its count, LibreOffice to install when it isn't there and reads the format;
    /// null when it drew everything.
    /// </summary>
    internal LeftOutNotice? LeftOutNotice(HDocument document, string format)
    {
        if (document.LeftOut.IsEmpty)
            return null;
        var parts = document.LeftOut.Kinds
            .Select(kind => new LeftOutPart(LeftOutKey(kind.Kind), kind.Kind == HLeftOutKind.VerticalText ? 0 : kind.Count))
            .ToList();
        var key = !HangulFormats.Contains(format) && !(_libreOffice ??= _findLibreOffice())
            ? "notice.renderer_left_out_libreoffice"
            : "notice.renderer_left_out";
        return new LeftOutNotice(key, parts);
    }

    private static string LeftOutKey(HLeftOutKind kind) => "notice.renderer_left_out." + kind switch
    {
        HLeftOutKind.Chart => "charts",
        HLeftOutKind.SmartArt => "smartart",
        HLeftOutKind.ObjectLeftOut => "objects",
        HLeftOutKind.FormControl => "form_controls",
        HLeftOutKind.Video => "videos",
        HLeftOutKind.ObjectPictured => "objects_pictured",
        HLeftOutKind.FormControlPictured => "form_controls_pictured",
        HLeftOutKind.ChartPictured => "charts_pictured",
        HLeftOutKind.FormulaAsText => "formulas",
        _ => "vertical_text",
    };

    /// <summary>
    /// What the slide readers met in <paramref name="deck"/> that the slide renderer leaves out or draws another way, as
    /// the file's note (as for documents, above); null when it drew everything.
    /// </summary>
    internal LeftOutNotice? LeftOutNotice(SlideDeck deck) =>
        deck.LeftOut.Count == 0 ? null
        : new LeftOutNotice((_libreOffice ??= _findLibreOffice()) ? "notice.renderer_left_out" : "notice.renderer_left_out_libreoffice", deck.LeftOut);

    /// <summary>A deck → one PDF, or a picture per slide (the PDF options' page range and resolution, then the image options).</summary>
    private async Task<IReadOnlyList<string>> ConvertSlidesAsync(ConversionStep step, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        var deck = await Task.Run(() => SlideFormats.Read(step.InputPath, step.From, cancellationToken), cancellationToken);
        progress?.Report(0.2);
        var written = await WriteSlidesAsync(step, deck, progress, cancellationToken);
        if (written.Count > 0 && LeftOutNotice(deck) is { } leftOut)
            step.LeftOut?.Invoke(leftOut);
        return written;
    }

    private static async Task<IReadOnlyList<string>> WriteSlidesAsync(ConversionStep step, SlideDeck deck, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        var pages = progress is null ? null : new Progress<double>(p => progress.Report(0.2 + 0.8 * p));
        if (step.To == "pdf")
        {
            var pdf = await Task.Run(() => SlideOutput.ToPdf(deck, pages, cancellationToken, step.Preset.Document.PdfA), cancellationToken);
            if (step.Output.Allocate("pdf") is not { } target)
                return [];
            await File.WriteAllBytesAsync(target, pdf, cancellationToken);
            progress?.Report(1);
            return [target];
        }
        return await Task.Run<IReadOnlyList<string>>(() =>
        {
            var slides = PageRange.Parse(step.Preset.Pdf.PageRange, deck.Slides.Count);
            var dpi = (float)Math.Clamp(step.Preset.Pdf.RenderDpi, 36, 1200);
            // A large slide at a high resolution would take gigabytes: the resolution comes down to fit.
            var inches = deck.Width / 72.0 * (deck.Height / 72.0);
            dpi = (float)Math.Min(dpi, Math.Sqrt(MaxSlidePixels / Math.Max(inches, 1e-6)));
            var (_, extension) = ImageEncoder.OutputFormat(step.To, step.Preset.Image);
            var written = new List<string>();
            var done = 0;
            foreach (var bitmap in SlideOutput.ToBitmaps(deck, dpi, slides, cancellationToken))
            {
                var number = slides[done] + 1;
                using (bitmap)
                using (var data = bitmap.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100))
                using (var image = new MagickImage(data.ToArray()))
                {
                    image.Density = new Density(dpi, dpi, DensityUnit.PixelsPerInch);
                    ImageEncoder.ApplyOptions(image, step.Preset.Image, step.To);
                    if (step.Output.Allocate(extension, slides.Count > 1 ? $"_p{number}" : null) is { } path)
                    {
                        ImageEncoder.WriteImage(image, path, step.To);
                        written.Add(path);
                    }
                }
                done++;
                progress?.Report(0.2 + 0.8 * done / slides.Count);
            }
            return written;
        }, cancellationToken);
    }

    [GeneratedRegex(@"<\w+:(?:ole|chart)\b")]
    private static partial Regex HwpxOle();

    /// <summary>An hp:ole with its binaryItemIDRef (its BinData item).</summary>
    [GeneratedRegex(@"<\w+:ole\b[^>]*?\sbinaryItemIDRef=""([^""]*)""")]
    private static partial Regex HwpxOleRef();

    /// <summary>An opf:item of an HWPX manifest with its id and href (in either order).</summary>
    [GeneratedRegex(@"<\w+:item\b(?=[^>]*?\sid=""([^""]*)"")(?=[^>]*?\shref=""([^""]*)"")[^>]*>")]
    private static partial Regex HwpxManifestItem();

    /// <summary>A DrawingML chart part: its root element is c:chartSpace.</summary>
    [GeneratedRegex(@"^\s*(?:<\?xml[^>]*\?>\s*)?<(?:\w+:)?chartSpace\b")]
    private static partial Regex ChartSpaceRoot();

    /// <summary>An hp:chart with its chartIDRef (the chart part's path).</summary>
    [GeneratedRegex(@"<\w+:chart\b[^>]*?\schartIDRef=""([^""]*)""")]
    private static partial Regex HwpxChartRef();

    /// <summary>An hp:default branch of an hp:switch (what a reader without the case's namespace takes).</summary>
    [GeneratedRegex(@"<(\w+):default\b.*?</\1:default>", RegexOptions.Singleline)]
    private static partial Regex HwpxDefaultBranch();

    /// <summary>
    /// A form control the renderer doesn't draw: a list box or a scroll bar (buttons, check boxes, radio buttons, edit
    /// and combo boxes are drawn as 한글 prints them, HwpxReader.FormControl).
    /// </summary>
    [GeneratedRegex(@"<\w+:(?:listBox|scrollBar)\b")]
    private static partial Regex HwpxFormControl();

    [GeneratedRegex(@"<\w+:video\b")]
    private static partial Regex HwpxVideo();

    [GeneratedRegex(@"<o:OLEObject\b")]
    private static partial Regex WordOle();

    /// <summary>An embedded object with its picture and its o:OLEObject.</summary>
    [GeneratedRegex(@"<w:object\b[^>]*>.*?</w:object>", RegexOptions.Singleline)]
    private static partial Regex WordObject();

    /// <summary>The program an o:OLEObject belongs to.</summary>
    [GeneratedRegex(@"<o:OLEObject\b[^>]*?\sProgID=""([^""]*)""")]
    private static partial Regex WordOleProgram();

    /// <summary>The relationship of an object's picture.</summary>
    [GeneratedRegex(@"<v:imagedata\b[^>]*?\sr:id=""([^""]*)""")]
    private static partial Regex WordObjectPicture();

    [GeneratedRegex(@"<c:chart\b")]
    private static partial Regex WordChart();

    /// <summary>A chart part of a Word package (word/charts/chart1.xml; chartEx parts too, which aren't drawn).</summary>
    [GeneratedRegex(@"^word/charts/chart(?:Ex)?\d*\.xml$", RegexOptions.IgnoreCase)]
    private static partial Regex WordChartPart();

    /// <summary>A SmartArt part of a Word package: a diagram's data (data1.xml) or the drawing Word saves of it (drawing1.xml).</summary>
    [GeneratedRegex(@"^word/diagrams/(data|drawing)\d*\.xml$", RegexOptions.IgnoreCase)]
    private static partial Regex WordDiagramPart();

    /// <summary>An ActiveX control (w:control in a w:object), drawn only as the picture Word saved of it.</summary>
    [GeneratedRegex(@"<w:control\b")]
    private static partial Regex WordControl();

    [GeneratedRegex(@"<dgm:relIds\b")]
    private static partial Regex WordSmartArt();

    [GeneratedRegex(@"<draw:object(?:-ole)?\b")]
    private static partial Regex OdtObject();

    /// <summary>A draw:object (not -ole) with its xlink:href; an inline one (no href) doesn't match, and isn't drawn here.</summary>
    [GeneratedRegex(@"<draw:object\b(?!-)[^>]*?\sxlink:href=""([^""]*)""")]
    private static partial Regex OdtObjectHref();

    [GeneratedRegex(@"<form:\w")]
    private static partial Regex OdtFormControl();
}
