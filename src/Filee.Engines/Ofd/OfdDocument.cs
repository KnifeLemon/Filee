// OFD pages at their fixed positions (GB/T 33190-2016), for PDF, pictures and SVG: every page is drawn as the file
// describes it, in millimetres from its top-left corner, instead of being laid out again (OfdReader does that for
// DOCX, HWPX, text and the other editable targets). The pages become the fixed-page model XPS uses (Xps/XpsModel:
// canvases, paths, glyph runs and brushes), so the PDF keeps its text as text with subset fonts and pictures of a page
// look like its PDF.
//
// A package's documents follow one another. Page size: the page's Area, its template's, else the document's. Drawing
// order: background templates, the page's background layers, body, foreground templates, foreground layers; then the
// annotations' appearances, then the seals of the signatures (OfdDocument.Seals).
//
// Parts: OfdResources (fonts, pictures, colour spaces, drawing parameters, vector graphics), OfdPageReader (objects),
// OfdPageReader.Text, OfdPageReader.Brushes, OfdGeometry (paths), OfdPictures.
//
// Pictures that can't be decoded and embedded fonts that can't be used are named in the file's result (LeftOut); the
// text of such a font is drawn with an installed one. Encrypted documents are refused, as in OfdReader.
//
// Hostile files: the package and its XML are read within DocumentLimits (OfdPackage); objects, points, nesting and
// pages count against XpsLimits; a vector graphic inside itself is not drawn again; a seal's own OFD is read one level
// deep.

using System.Xml.Linq;
using Filee.Core.Conversion;
using Filee.Engines.Documents;
using Filee.Engines.Drawings;
using Filee.Engines.Rendering;
using Filee.Engines.Typesetting;
using Filee.Engines.Xps;
using SkiaSharp;

namespace Filee.Engines.Ofd;

/// <summary>What the pages of a file and of the seals inside it share: limits, fonts and what was left out.</summary>
internal sealed class OfdSession(XpsLimits limits)
{
    public XpsBudget Budget { get; } = new(limits);

    public FontResolver Fonts { get; } = new();

    public XpsSubsetCheck Subsets { get; } = new();

    public int PicturesLeftOut { get; set; }

    public HashSet<string> FontsReplaced { get; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>An OFD file opened for drawing.</summary>
internal sealed partial class OfdDocument : IFixedPages, IXpsPageOwner
{
    /// <summary>Millimetres → points.</summary>
    public const float PointsPerUnit = 72f / 25.4f;

    /// <summary>Annotations drawn per page, and templates a page names.</summary>
    private const int MaxAnnotations = 1_000, MaxTemplates = 32;

    private readonly OfdPackage _package;
    private readonly int _depth;
    private readonly List<PageReference> _pages = [];
    private readonly List<IDisposable> _owned = [];
    private readonly Dictionary<string, XElement?> _parts = new(StringComparer.OrdinalIgnoreCase);

    private sealed record PageReference(Body Body, string? Id, string? Part);

    /// <summary>One document of the package (a DocBody).</summary>
    private sealed class Body(string folder, OfdResources resources, SKSize area)
    {
        public string Folder { get; } = folder;

        public OfdResources Resources { get; } = resources;

        public SKSize Area { get; } = area;

        public Dictionary<string, (string Part, string? ZOrder)> Templates { get; } = new(StringComparer.Ordinal);

        /// <summary>Annotation files by page ID.</summary>
        public Dictionary<string, List<string>> Annotations { get; } = new(StringComparer.Ordinal);

        /// <summary>Seals by page ID, in the signatures' order.</summary>
        public Dictionary<string, List<Stamp>> Stamps { get; } = new(StringComparer.Ordinal);
    }

    private OfdDocument(OfdPackage package, OfdSession session, int depth)
    {
        _package = package;
        _depth = depth;
        Session = session;
    }

    public OfdSession Session { get; }

    public XpsBudget Budget => Session.Budget;

    public int Count => _pages.Count;

    public string? Title { get; private set; }

    public IReadOnlyList<OutlineEntry> Outline { get; private set; } = [];

    float IXpsPageOwner.PointsPerPageUnit => PointsPerUnit;

    /// <summary>None: only links to web addresses are kept.</summary>
    public IReadOnlySet<string> Targets { get; } = new HashSet<string>();

    public bool PlaceDestination(string name) => false;

    /// <summary>Opens an OFD file and reads its page list.</summary>
    public static OfdDocument Open(string path, CancellationToken cancellationToken = default, XpsLimits? limits = null) =>
        Open(new OfdPackage(path), new OfdSession(limits ?? XpsLimits.Default), 0, cancellationToken);

    private static OfdDocument Open(OfdPackage package, OfdSession session, int depth, CancellationToken cancellationToken)
    {
        var document = new OfdDocument(package, session, depth);
        try
        {
            document.ReadStructure(cancellationToken);
            return document;
        }
        catch
        {
            document.Dispose();
            throw;
        }
    }

    // ───────────────────────── Structure ─────────────────────────

    private void ReadStructure(CancellationToken cancellationToken)
    {
        if (Part("OFD.xml") is not { Name.LocalName: "OFD" } ofd)
            throw new InvalidDataException("The file is not an OFD document (it has no OFD.xml).");
        OfdReader.RefuseEncrypted(_package, ofd);
        var outline = new List<OutlineEntry>();
        foreach (var docBody in OfdReader.Children(ofd, "DocBody"))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var docPath = OfdPackage.Resolve("", OfdReader.Child(docBody, "DocRoot")?.Value)
                          ?? throw new InvalidDataException("The OFD file names no document (DocRoot).");
            var document = Part(docPath) ?? throw new InvalidDataException($"The OFD package has no {docPath}.");
            var title = OfdReader.Child(OfdReader.Child(docBody, "DocInfo"), "Title")?.Value.Trim();
            Title ??= string.IsNullOrEmpty(title) ? null : title;
            ReadDocument(document, OfdPackage.DirName(docPath), docBody, outline);
        }
        if (_pages.Count == 0)
            throw new InvalidDataException("The OFD document has no pages.");
        Outline = outline;
    }

    private void ReadDocument(XElement document, string folder, XElement docBody, List<OutlineEntry> outline)
    {
        var common = OfdReader.Child(document, "CommonData");
        var resources = new OfdResources(null);
        foreach (var res in OfdReader.Children(common, "PublicRes").Concat(OfdReader.Children(common, "DocumentRes")))
            LoadResources(resources, OfdPackage.Resolve(folder, res.Value), folder);
        LoadResources(resources, OfdPackage.Resolve(folder, "Res.xml"), folder);
        resources.DefaultColorSpace = OfdReader.Child(common, "DefaultCS")?.Value.Trim();

        var body = new Body(folder, resources, Area(OfdReader.Child(common, "PageArea")) ?? new SKSize(210, 297));
        foreach (var template in OfdReader.Children(common, "TemplatePage"))
        {
            if (OfdReader.Attr(template, "ID") is { } id && OfdReader.PagePath(folder, OfdReader.Attr(template, "BaseLoc")) is { } part)
                body.Templates.TryAdd(id, (part, OfdReader.Attr(template, "ZOrder")));
        }

        var first = _pages.Count;
        foreach (var page in OfdReader.Children(OfdReader.Child(document, "Pages"), "Page"))
        {
            if (_pages.Count >= Budget.Limits.MaxPages)
                throw DocumentLimits.TooLarge($"The document has more than {DocumentLimits.Count(Budget.Limits.MaxPages)} pages.");
            _pages.Add(new PageReference(body, OfdReader.Attr(page, "ID"), OfdReader.PagePath(folder, OfdReader.Attr(page, "BaseLoc"))));
        }

        ReadAnnotationList(document, body);
        if (_depth == 0)
        {
            ReadStamps(docBody, body);
            var pages = new Dictionary<string, int>(StringComparer.Ordinal);
            for (var i = first; i < _pages.Count; i++)
            {
                if (_pages[i].Id is { } id)
                    pages.TryAdd(id, i);
            }
            ReadOutline(OfdReader.Child(document, "Outlines"), pages, 0, outline);
        }
    }

    private void ReadAnnotationList(XElement document, Body body)
    {
        var listPart = OfdPackage.Resolve(body.Folder, OfdReader.Child(document, "Annotations")?.Value);
        foreach (var page in OfdReader.Children(Optional(listPart), "Page"))
        {
            if (OfdReader.Attr(page, "PageID") is not { } id
                || OfdPackage.Resolve(OfdPackage.DirName(listPart!), OfdReader.Child(page, "FileLoc")?.Value) is not { } file)
                continue;
            if (!body.Annotations.TryGetValue(id, out var files))
                body.Annotations[id] = files = [];
            if (files.Count < 8)
                files.Add(file);
        }
    }

    /// <summary>The bookmarks (Outlines / OutlineElem) that lead to a page.</summary>
    private static void ReadOutline(XElement? container, Dictionary<string, int> pages, int level, List<OutlineEntry> outline)
    {
        const int maxEntries = 20_000, maxLevel = 32;
        if (level >= maxLevel)
            return;
        foreach (var element in OfdReader.Children(container, "OutlineElem"))
        {
            if (outline.Count >= maxEntries)
                return;
            var target = OfdReader.Child(element, "Actions")?.Descendants().FirstOrDefault(e => e.Name.LocalName == "Dest");
            var title = OfdReader.Attr(element, "Title")?.Trim();
            var shown = !string.IsNullOrEmpty(title) && OfdReader.Attr(target, "PageID") is { } id && pages.ContainsKey(id);
            if (shown)
            {
                var top = OfdReader.Number(OfdReader.Attr(target, "Top")) is { } y and > 0 ? (float)y * PointsPerUnit : 0;
                outline.Add(new OutlineEntry(title!, pages[OfdReader.Attr(target, "PageID")!], top, level));
            }
            ReadOutline(element, pages, shown ? level + 1 : level, outline);
        }
    }

    // ───────────────────────── Pages ─────────────────────────

    /// <summary>Page <paramref name="index"/> drawn into the page model.</summary>
    public PageContent Page(int index, CancellationToken cancellationToken = default)
    {
        var (canvas, size) = ReadPage(index, cancellationToken);
        return XpsPageWriter.Write(canvas, size, this);
    }

    /// <summary>Page <paramref name="index"/>'s elements and its size, in millimetres.</summary>
    public (XpsCanvas Canvas, SKSize Size) ReadPage(int index, CancellationToken cancellationToken = default)
    {
        while (true)
        {
            var reader = new OfdPageReader(this, cancellationToken);
            var page = ReadPage(_pages[index], reader);
            // A font whose outlines are damaged where the page needs them would fail the PDF: the page is read again
            // with an installed font in its place.
            var damaged = false;
            foreach (var (font, glyphs) in reader.EmbeddedGlyphs)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (Session.Subsets.CanSubset(font.Font!, [.. glyphs]))
                    continue;
                font.Damaged = damaged = true;
            }
            if (!damaged)
                return page;
        }
    }

    private (XpsCanvas Canvas, SKSize Size) ReadPage(PageReference reference, OfdPageReader reader)
    {
        var body = reference.Body;
        var root = new XpsCanvas();
        SKSize? area = null;
        // Background, body, foreground: at each level the templates' content, then the page's.
        var levels = new List<(XElement Element, OfdResources Resources)>[] { [], [], [] };
        if (Part(reference.Part, keep: false) is { } content)
        {
            area = Area(OfdReader.Child(content, "Area"));
            foreach (var use in OfdReader.Children(content, "Template").Take(MaxTemplates))
            {
                if (OfdReader.Attr(use, "TemplateID") is not { } id || !body.Templates.TryGetValue(id, out var known) || Part(known.Part) is not { } template)
                    continue;
                area ??= Area(OfdReader.Child(template, "Area"));
                var resources = PageResources(template, known.Part, body);
                levels[Level(OfdReader.Attr(use, "ZOrder") ?? known.ZOrder, 0)].AddRange(Layers(template).OrderBy(LayerLevel).Select(l => (l, resources)));
            }
            var own = PageResources(content, reference.Part!, body);
            foreach (var layer in Layers(content))
                levels[LayerLevel(layer)].Add((layer, own));
            foreach (var (element, resources) in levels.SelectMany(l => l))
                reader.Read(element, resources, root, SKMatrix.Identity);
            if (reference.Id is { } page && body.Annotations.TryGetValue(page, out var files))
                Annotations(files, own, reader, root);
        }
        if (reference.Id is { } stamped && body.Stamps.TryGetValue(stamped, out var stamps))
            DrawStamps(stamps, reader, root);
        if (_depth == 0) // a seal lies on the page: its invisible text would not be under everything
            root.Children.InsertRange(0, reader.Hidden);
        var size = area ?? body.Area;
        var max = Budget.Limits.MaxPageSide / PointsPerUnit;
        return (root, new SKSize(Math.Min(size.Width, max), Math.Min(size.Height, max)));
    }

    /// <summary>A page's layers (Content / Layer), and objects some writers put beside them.</summary>
    private static IEnumerable<XElement> Layers(XElement page) => OfdReader.Child(page, "Content")?.Elements() ?? [];

    private static int LayerLevel(XElement layer) => Level(layer.Name.LocalName == "Layer" ? OfdReader.Attr(layer, "Type") : null, 1);

    private static int Level(string? value, int other) => value?.Trim() switch
    {
        "Background" => 0,
        "Body" => 1,
        "Foreground" => 2,
        _ => other,
    };

    /// <summary>The appearances of the page's annotations, each in the coordinates of its boundary.</summary>
    private void Annotations(List<string> files, OfdResources resources, OfdPageReader reader, XpsCanvas root)
    {
        foreach (var annotation in files.SelectMany(f => OfdReader.Children(Optional(f), "Annot")).Take(MaxAnnotations))
        {
            if (!OfdPageReader.Bool(OfdReader.Attr(annotation, "Visible"), true))
                continue;
            foreach (var appearance in OfdReader.Children(annotation, "Appearance"))
            {
                var box = OfdReader.Box(OfdReader.Attr(appearance, "Boundary")) ?? default;
                reader.Read(appearance, resources, root, SKMatrix.CreateTranslation((float)box.X, (float)box.Y));
            }
        }
    }

    /// <summary>A page area's size in millimetres; null when it gives none.</summary>
    private static SKSize? Area(XElement? area) =>
        OfdReader.PageArea(area) is var (width, height) ? new SKSize((float)width, (float)height) : null;

    public IReadOnlyList<LeftOutPart> LeftOut
    {
        get
        {
            var parts = new List<LeftOutPart>();
            if (Session.PicturesLeftOut > 0)
                parts.Add(new LeftOutPart("notice.renderer_left_out.pictures", Session.PicturesLeftOut));
            if (Session.FontsReplaced.Count > 0)
                parts.Add(new LeftOutPart("notice.renderer_left_out.fonts", Session.FontsReplaced.Count));
            return parts;
        }
    }

    // ───────────────────────── Parts ─────────────────────────

    /// <summary>The root of an XML part; null when the package has none. Parts several pages use are kept.</summary>
    private XElement? Part(string? name, bool keep = true)
    {
        if (name is null)
            return null;
        if (_parts.TryGetValue(name, out var root))
            return root;
        root = _package.LoadXml(name)?.Root;
        if (keep)
            _parts[name] = root;
        return root;
    }

    /// <summary>An XML part that may be missing or damaged (null then) without failing the conversion.</summary>
    private XElement? Optional(string? name)
    {
        try
        {
            return Part(name, keep: false);
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }

    public T Track<T>(T owned) where T : IDisposable
    {
        _owned.Add(owned);
        return owned;
    }

    public void Dispose()
    {
        foreach (var owned in _owned)
            owned.Dispose();
        _owned.Clear();
        _package.Dispose();
    }
}
