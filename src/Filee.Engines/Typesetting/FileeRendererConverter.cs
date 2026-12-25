// Filee's own document renderer as an engine (id "layout", "Filee renderer"): HWPX, HWP (through the HWPX package its
// records become, Hwp/Binary) and the documents Filee reads into its document model (Word, ODT, RTF, text, Markdown,
// HTML, e-books, CSV / TSV tables, and Pandoc's formats when Pandoc is there) → PDF in one step, read, laid out and
// written in-process. The default document → PDF engine; turned off in Settings → Engines, the engine is unavailable and
// those files go through the HWPX writer and rhwp.
// Slide decks (SlideFormats: PPTX, PPTM, POTX, POTM, PPSX, PPT through the PPTX package it translates to, and ODP,
// OTP, FODP through OdfDrawReader) → PDF, PNG and JPG go through Filee's slide renderer (Slides/): a page or a picture
// per slide. Spreadsheets (sheet print), other presentations and PDF keep their own routes.
//
// It converts every file it reads and says what it left out: the readers count what they meet that the engine can't draw
// (HDocument.LeftOut: charts, embedded objects drawn from their saved pictures or left out, vertical text, ...) and the
// file's result names each kind once, with LibreOffice to install when it would draw a Word or OpenDocument file
// faithfully (LeftOutNotice). A deck says the same from what the slide readers met (SlideDeck.LeftOut: charts, objects
// drawn from their pictures, effects, ...).
//
// With LibreOffice installed, a file with something the engine doesn't draw goes there instead. Its edges are Checked and
// DrawsNamed: when LibreOffice takes such files of the format over (ConversionEdge.HandedOver), FirstUnsupported looks
// through the file first for OLE objects (but a Word equation (MathType, Equation.3) with its picture, and an HWP / HWPX
// object with a picture or a DrawingML chart part ChartReader draws), charts other than the DrawingML ones ChartReader
// draws, form controls it doesn't draw (ActiveX controls, ODF form controls, 한글's list boxes and scroll bars) and
// SmartArt without the drawing Word saves with it. A DOC or HWP is looked through as the package it becomes; a deck by
// SlideCapabilities (charts, effects, ...). Everything it names the reader counts as well (RendererNoticeTests), since
// the file comes back here when LibreOffice isn't installed or fails on it (JobQueue).
// Pictures of document pages go on from the PDF through PDFium, which applies the image options; pictures of slides are
// drawn directly, with the image options applied here.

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
using OdfNames = Filee.Engines.Hwp.Hwpx.Odt.Odf;

namespace Filee.Engines.Typesetting;

/// <summary>Lays documents out with Filee's layout engine and writes them as PDF.</summary>
public sealed partial class FileeRendererConverter : IConverter, ICapabilityCheck, IImageTransformer
{
    /// <summary>
    /// Below rhwp's HWPX → PDF (10) even with the most an engine left out of the priority list adds (9), so it wins
    /// wherever it is on.
    /// </summary>
    private const int Cost = 1;

    /// <summary>
    /// Cost of a document another engine made of the file (<see cref="Intermediates"/>): below the HWPX writer and rhwp
    /// (14 and up), above an engine made for the file (WeasyPrint for a mail's HTML).
    /// </summary>
    private const int IntermediateCost = 10;

    /// <summary>
    /// Cost of a web page, a saved one and Markdown: 30 with the 9 of an engine left out of the priority list. Above
    /// WeasyPrint wherever it stands there (29 at most, after MHTML → HTML), which follows a page's CSS and is only there
    /// when the user installed it for these files; below the HWPX writer and rhwp (31).
    /// </summary>
    private const int PageCost = 21;

    private static readonly string[] Pages = ["html", "mhtml", "md"];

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
    /// The files another engine makes a document of on the way to PDF, by that document's format: data and maps a table,
    /// a mail its HTML, TeX and other markup Markdown (Pandoc), a Word backup its DOCX. Only for these sources, so no other
    /// file takes a detour through the renderer.
    /// </summary>
    private static readonly (string Format, string[] Sources)[] Intermediates =
    [
        ("csv", ["har", "ics", "json", "jsonl", "plist", "toml", "vcf", "xml", "yaml",
            "fit", "geojson", "gpkg", "gpx", "kml", "kmz", "osm", "rtz", "shp"]),
        ("html", ["eml", "msg"]),
        ("md", ["adoc", "man", "tex", "typ"]),
        ("docx", ["wbk"]),
    ];

    /// <summary>Decks → PDF and pictures, at cost 0.</summary>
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

    /// <summary>None while it is turned off, so no planner, however it was made, routes through it.</summary>
    public IReadOnlyList<ConversionEdge> Edges
    {
        get
        {
            if (!EngineEnvironment.FileeRenderer)
                return [];
            return Documents.Where(DocumentReaders.BuiltInFormats.Contains)
                .Concat((_pandoc ??= PandocConverter.Locate() is not null) ? DocumentReaders.PandocFormats : [])
                .Select(from => new ConversionEdge(from, "pdf", Pages.Contains(from) ? PageCost : Cost, Checked: true, DrawsNamed: true))
                .Concat(Slides.SelectMany(from => SlideFormats.Targets.Select(to => new ConversionEdge(from, to, 0, Checked: true, DrawsNamed: true))))
                .Concat(Intermediates.Select(i => new ConversionEdge(i.Format, "pdf", IntermediateCost, Sources: i.Sources)))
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

    /// <summary>False for a Word 6.0 / 95, Works or PowerPoint 95 file, which only LibreOffice reads.</summary>
    public bool Reads(string sourcePath, string sourceFormat) => DocumentReaders.Unsupported(sourcePath, sourceFormat) is null;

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
                // Building blocks and comments aren't on the pages, nor what an ODT's embedded objects hold.
                if (markers == WordMarkers && WordPartNotDrawn().IsMatch(name) || markers == OdtMarkers && name is not ("content.xml" or "styles.xml"))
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
                // What was in deleted text isn't on the page (the reader leaves it out as well).
                if (markers == WordMarkers)
                    xml = WithoutElements(WithoutElements(xml, "w:del"), "w:moveFrom");
                smartArt |= markers == WordMarkers && WordSmartArt().IsMatch(xml);
                foreach (var (pattern, feature) in markers)
                {
                    // ODT objects are looked at one by one, HWPX charts are drawn when ChartReader draws their part.
                    if (pattern.IsMatch(xml) && !(markers == OdtMarkers && OdtDrawn(package, entry, controls: ReferenceEquals(pattern, OdtFormControl())))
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
    /// <paramref name="xml"/> without the elements <paramref name="name"/> (with attributes) and what is in them; empty
    /// ones (the w:del of a deleted paragraph mark) stay. In one pass, whatever the file holds.
    /// </summary>
    internal static string WithoutElements(string xml, string name)
    {
        var (open, close) = ($"<{name} ", $"</{name}>");
        var start = xml.IndexOf(open, StringComparison.Ordinal);
        if (start < 0)
            return xml;
        var kept = new StringBuilder(xml.Length);
        var from = 0;
        while (start >= 0 && xml.IndexOf('>', start) is >= 0 and var tagEnd)
        {
            var next = tagEnd + 1;
            if (xml[tagEnd - 1] != '/')
            {
                var end = xml.IndexOf(close, next, StringComparison.Ordinal);
                if (end < 0)
                    break; // not well-formed: the reader refuses it
                kept.Append(xml, from, start - from);
                from = next = end + close.Length;
            }
            start = xml.IndexOf(open, next, StringComparison.Ordinal);
        }
        return kept.Append(xml, from, xml.Length - from).ToString();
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

    /// <summary>
    /// Whether the reader draws every embedded object of ODT part <paramref name="part"/> as what it is: a chart
    /// OdfChartReader draws, or a formula in the text (an equation). With <paramref name="controls"/>, whether it shows
    /// no form control instead. What a tracked deletion holds isn't on the pages.
    /// </summary>
    private static bool OdtDrawn(DocumentPackage package, System.IO.Compression.ZipArchiveEntry part, bool controls)
    {
        if (Loaded(package, part) is not { } root)
            return true; // the reader refuses the file with its reason
        var shown = root.Descendants().Where(e => e.Name.Namespace == OdfNames.Draw
            && (controls ? e.Name.LocalName == "control" : e.Name.LocalName is "object" or "object-ole")
            && !e.Ancestors(OdfNames.Text + "tracked-changes").Any()).Take(MaxOdtObjects + 1).ToList();
        return controls ? shown.Count == 0 : shown.Count <= MaxOdtObjects && shown.All(o => OdtObjectDrawn(package, o));
    }

    private static bool OdtObjectDrawn(DocumentPackage package, System.Xml.Linq.XElement embedded)
    {
        if (embedded.Name != OdfNames.Draw + "object")
            return false;
        if (embedded.Element(OdfNames.Office + "document") is { } inline)
            return Charts.OdfChartReader.Read(inline).Chart is not null;
        var folder = ((string?)embedded.Attribute(OdfNames.XLink + "href"))?.Trim() ?? "";
        if (folder.StartsWith("./", StringComparison.Ordinal))
            folder = folder[2..];
        folder = folder.TrimEnd('/');
        if (folder.Length == 0 || folder.Contains("..", StringComparison.Ordinal) || package.GetEntry(folder + "/content.xml") is not { } entry
            || Loaded(package, entry) is not { } content)
            return false;
        // A formula is an equation where it stands in the text; one that floats is its picture (OdtReader.Frame).
        if (content.Name == OdfNames.MathMl + "math")
            return (string?)embedded.Parent?.Attribute(OdfNames.Text + "anchor-type") == "as-char" && MathMLReader.Read(content) is not null;
        var styles = package.GetEntry(folder + "/styles.xml") is { } styleEntry ? Loaded(package, styleEntry) : null;
        return Charts.OdfChartReader.Read(content, styles).Chart is not null;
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
            var leftOut = HwpReader.ToHwpx(sourcePath, hwpx);
            // What the package doesn't have, then what is in it. (A 글맵시's shape is noted, not a reason for another engine.)
            var missing = leftOut.Kinds.Where(k => k.Kind != HLeftOutKind.TextArtShape).ToList();
            return missing.Count == 0 ? FirstUnsupported(hwpx, "hwpx")
                : missing[0].Kind switch
                {
                    HLeftOutKind.FormControl => "form controls",
                    HLeftOutKind.Video => "videos",
                    _ => "OLE objects and charts",
                };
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
            .Select(kind => new LeftOutPart(LeftOutKey(kind.Kind), kind.Kind is HLeftOutKind.VerticalText or HLeftOutKind.TextArtShape ? 0 : kind.Count))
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
        HLeftOutKind.TextArtShape => "wordart",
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

    /// <summary>Parts of a Word package that aren't drawn: the building blocks (word/glossary) and the comments.</summary>
    [GeneratedRegex(@"^word/(?:glossary/|comments)", RegexOptions.IgnoreCase)]
    private static partial Regex WordPartNotDrawn();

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

    /// <summary>A form control on a page; the forms' own definitions (form:form) are in nearly every ODT.</summary>
    [GeneratedRegex(@"<draw:control\b")]
    private static partial Regex OdtFormControl();
}
