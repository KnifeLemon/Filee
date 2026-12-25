// PPTX / PPTM / POTX / PPSX → the slide model (SlideModel.cs), for pictures of each slide (PDF, PNG, JPG) drawn by
// SlideRenderer without LibreOffice. PptxReader (Hwp/Hwpx/Pptx) stays the reader for the document writers: it turns a
// deck into flowing pages of text boxes, which is right for DOCX / HWPX output but not for a picture of each slide.
//
// What is read:
// - The presentation's slide size and slides in order (hidden ones left out, as PowerPoint's own PDF export does).
// - Each slide's layout, master and theme: background (slide → layout → master; bgPr fills and bgRef theme styles),
//   the master's and the layout's own shapes under the slide's (showMasterSp), placeholders inheriting position,
//   geometry, fill, line, text body properties and list styles from the layout's and master's placeholders, the
//   master's text styles and the presentation's default text style; theme colours under the colour map (with the
//   layout's and slide's overrides), theme fonts (+mj-lt, +mn-ea, script fonts by language) and theme style
//   references (fillRef, lnRef, fontRef, bgRef).
// - Shapes (preset and custom geometry), connectors, pictures (crop, fill rectangle, tiles, recolouring), groups, tables
//   (with tableStyles.xml styles), SmartArt from the drawing PowerPoint keeps with it, charts from their chart part
//   (ChartReader; drawn by ChartDrawer, a picture of them for what takes pictures), OLE objects and other charts as the
//   picture stored for them, mc:AlternateContent through its fallback (an Office 2016 chart through its choice when
//   ChartReader reads its part, and content with Office Math through its choice: PowerPoint's equations, a14:m among
//   a paragraph's runs, are drawn as equations rather than from the fallback's picture of them).
// - Fills: solid, gradient (linear, circle, rectangle; group fill), picture, pattern. Lines: width, dash, cap, join,
//   compound, arrowheads.
// - Read to be written as another deck (editable, for the ODP writer), what a picture doesn't need too: hidden slides,
//   speaker notes, slide names, and shapes' names, descriptions and links (web addresses and other slides). Masters'
//   shapes stay among each slide's, as for drawing.
// - Effects and 3D: PptxSlideReader.Effects.cs; WordArt: PptxSlideReader.Text.cs; ink without a picture:
//   PptxSlideReader.Ink.cs.
// What is left out the capability check (SlideCapabilities) names, and its pass run to the end is the deck's note when
// the renderer draws the deck anyway (SlideDeck.LeftOut).
//
// Hostile input: parts through DocumentPackage (sizes, inflate ratio, XML depth and elements), DocumentBudget for
// paragraphs, objects and group nesting, and limits for the whole deck on path commands (each path counts as one more,
// every time a shape uses the geometry) and on shape tree elements visited (a master or layout counts again for every
// slide on it). Work that would repeat is done once: a slide listed twice is read once, mc:AlternateContent is unwrapped
// in a loop, custom geometry is read once per element, a layout's or master's placeholders and a theme's colours and
// fonts once per part, and a SmartArt drawing already being drawn is not drawn inside itself.

using System.Globalization;
using System.Xml.Linq;
using Filee.Engines.Charts;
using Filee.Engines.Documents;
using Filee.Engines.Odf.Draw;
using SkiaSharp;

namespace Filee.Engines.Slides;

internal sealed partial class PptxSlideReader
{
    private static readonly XNamespace P = "http://schemas.openxmlformats.org/presentationml/2006/main";
    private static readonly XNamespace A = DrawingColors.A;

    /// <summary>Office 2010's drawing extensions: PowerPoint's equations are a14:m among a paragraph's runs.</summary>
    private static readonly XNamespace A14 = "http://schemas.microsoft.com/office/drawing/2010/main";
    private static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace Dsp = "http://schemas.microsoft.com/office/drawing/2008/diagram";

    /// <summary>EMU per point.</summary>
    private const double EmuPerPoint = 12700;

    /// <summary>Path commands of custom geometry in one deck at most, each path counting as one more.</summary>
    private const int MaxDeckCommands = 2_000_000;

    /// <summary>Points of a path command that are read (a cubic Bézier has three).</summary>
    private const int MaxCommandPoints = 3;

    /// <summary>Stops of a gradient that are read (PowerPoint makes at most ten).</summary>
    private const int MaxGradientStops = 1024;

    /// <summary>
    /// Shape tree elements visited per XML element the package may hold: a master's and a layout's shapes are visited
    /// again for every slide on them, so this bounds slides × template shapes.
    /// </summary>
    private const int VisitsPerElement = 4;

    private readonly SlidePackage _package;
    private readonly DocumentBudget _budget;
    private readonly CancellationToken _cancellationToken;
    private XElement? _defaultTextStyle;
    private XElement? _tableStyles;
    private long _commands;
    private long _visits;
    private readonly long _maxVisits;
    private readonly ChartBudget _charts = new();

    /// <summary>Custom geometry (a:custGeom) read, with what one use of it costs against <see cref="MaxDeckCommands"/>.</summary>
    private readonly Dictionary<XElement, (GeometryDefinition Definition, int Cost)> _customGeometry = new(ReferenceEqualityComparer.Instance);

    /// <summary>The placeholders of a layout or master, by index and by kind.</summary>
    private readonly Dictionary<XElement, Placeholders> _placeholders = new(ReferenceEqualityComparer.Instance);

    /// <summary>A theme part's colours, fonts and format scheme ("" = no theme).</summary>
    private readonly Dictionary<string, (DrawingColors Colors, ThemeFonts Fonts, XElement? FormatScheme)> _themes = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>A theme's colours under a colour map.</summary>
    private readonly Dictionary<(string Theme, XElement? Map), DrawingColors> _mappedColors = [];

    /// <summary>The SmartArt drawings being drawn, from the outermost in.</summary>
    private readonly HashSet<string> _drawings = new(StringComparer.OrdinalIgnoreCase);

    private readonly bool _editable;

    /// <summary>The names of the deck's slides by part, for links to them (editable decks only).</summary>
    private readonly Dictionary<string, string> _slideNames = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Characters of a name, description or link kept.</summary>
    private const int MaxDescription = 4096;

    private PptxSlideReader(SlidePackage package, CancellationToken cancellationToken, bool editable = false)
    {
        _editable = editable;
        _package = package;
        _budget = new DocumentBudget(package.Limits);
        _cancellationToken = cancellationToken;
        _maxVisits = (long)VisitsPerElement * package.Limits.MaxXmlElements;
    }

    /// <summary>Reads the deck at <paramref name="path"/>.</summary>
    /// <param name="leftOut">Also count what the renderer leaves out or draws another way, for the deck's note (<see cref="SlideDeck.LeftOut"/>).</param>
    /// <param name="editable">Read to be written as another deck, not to be drawn: with hidden slides, notes, names and links.</param>
    public static SlideDeck Read(string path, DocumentLimits? limits = null, CancellationToken cancellationToken = default, bool leftOut = false,
        bool editable = false)
    {
        using var package = SlidePackage.Open(path, limits);
        var deck = new PptxSlideReader(package, cancellationToken, editable).ReadDeck();
        if (leftOut)
        {
            var counted = new SlideLeftOut();
            SlideCapabilities.Count(package, counted, cancellationToken, editable);
            deck.LeftOut.AddRange(counted.Parts);
        }
        return deck;
    }

    /// <summary>
    /// A reader of the SmartArt drawings a Word document keeps with its diagrams (see <see cref="Diagram"/>), over the
    /// document reader's open package; its budget and parts are shared by every diagram of the document.
    /// </summary>
    internal static PptxSlideReader ForDiagrams(SlidePackage package, CancellationToken cancellationToken = default) =>
        new(package, cancellationToken);

    /// <summary>
    /// SmartArt of a Word document part (its a:graphicData) as the drawing Word saved with it, drawn into a box
    /// <paramref name="width"/> × <paramref name="height"/> points: a deck of one slide that size, with no background.
    /// Null when there is no drawing. Scheme colours and theme fonts come from the document's theme.
    /// </summary>
    internal SlideDeck? Diagram(string part, XElement graphicData, float width, float height)
    {
        if (width <= 0 || height <= 0 || !float.IsFinite(width) || !float.IsFinite(height))
            return null;
        var themePart = _package.TargetOfType(_package.MainPart ?? part, "/theme") ?? _package.TargetOfType(part, "/theme") ?? "";
        var theme = Theme(themePart);
        var context = new SlideContext { SlidePart = part, Slide = graphicData, Colors = theme.Colors, Fonts = theme.Fonts, FormatScheme = theme.FormatScheme };
        var xfrm = new XElement(A + "xfrm",
            new XElement(A + "off", new XAttribute("x", 0), new XAttribute("y", 0)),
            new XElement(A + "ext", new XAttribute("cx", Math.Round(width * EmuPerPoint)), new XAttribute("cy", Math.Round(height * EmuPerPoint))));
        if (SmartArt(context, part, graphicData, xfrm) is not { Children.Count: > 0 } group)
            return null;
        var deck = new SlideDeck { Width = width, Height = height };
        var slide = new Slide();
        slide.Elements.Add(group);
        deck.Slides.Add(slide);
        return deck;
    }

    private static float Points(double emu) => (float)(emu / EmuPerPoint);

    private static double Number(XAttribute? attribute, double fallback = 0) =>
        double.TryParse((string?)attribute, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value)
            ? Math.Clamp(value, -1e13, 1e13)
            : fallback;

    private static bool Flag(XAttribute? attribute, bool fallback = false) =>
        (string?)attribute switch
        {
            "1" or "true" or "on" => true,
            "0" or "false" or "off" => false,
            _ => fallback,
        };

    // ───────────────────────── Deck and slides ─────────────────────────

    private SlideDeck ReadDeck()
    {
        var presentationPart = _package.MainPart ?? "ppt/presentation.xml";
        var presentation = _package.Part(presentationPart);
        if (presentation is null || presentation.Name != P + "presentation")
            throw new InvalidDataException("The file is not a PowerPoint presentation (no ppt/presentation.xml).");
        _defaultTextStyle = presentation.Element(P + "defaultTextStyle");
        _tableStyles = _package.Part(_package.TargetOfType(presentationPart, "/tableStyles"));
        var size = presentation.Element(P + "sldSz");
        var width = Number(size?.Attribute("cx")) is >= 914400 / 10 and <= 51206400 and var cx ? cx : 12192000;
        var height = Number(size?.Attribute("cy")) is >= 914400 / 10 and <= 51206400 and var cy ? cy : 6858000;
        var deck = new SlideDeck { Width = Points(width), Height = Points(height) };

        // A slide listed again (a damaged or hostile list) is read once.
        var listed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var slides = new List<(string Part, XElement Slide, bool Hidden)>();
        foreach (var id in presentation.Element(P + "sldIdLst")?.Elements(P + "sldId") ?? [])
        {
            _cancellationToken.ThrowIfCancellationRequested();
            var slidePart = _package.Target(presentationPart, (string?)id.Attribute(R + "id"));
            if (slidePart is null || !listed.Add(slidePart) || _package.Part(slidePart) is not { } slide || slide.Name != P + "sld")
                continue;
            slides.Add((slidePart, slide, !Flag(slide.Attribute("show"), true)));
        }
        if (_editable)
            NameSlides(slides);
        long notes = 0;
        for (var i = 0; i < slides.Count; i++)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            var (slidePart, slide, hidden) = slides[i];
            if (hidden && !_editable)
                continue;
            var read = ReadSlide(slidePart, slide, i + 1);
            if (_editable)
            {
                read.Hidden = hidden;
                read.Name = _slideNames[slidePart];
                read.Notes = PptxNotes.Read(_package, slidePart, ref notes);
            }
            deck.Slides.Add(read);
        }
        return deck;
    }

    /// <summary>A name of its own for each slide: the file's, else Impress's "page1", "page2", ... by its place.</summary>
    private void NameSlides(List<(string Part, XElement Slide, bool Hidden)> slides)
    {
        var taken = new HashSet<string>(Enumerable.Range(1, slides.Count).Select(PageName), StringComparer.Ordinal);
        for (var i = 0; i < slides.Count; i++)
        {
            var name = Cut((string?)slides[i].Slide.Element(P + "cSld")?.Attribute("name"));
            _slideNames[slides[i].Part] = name is not null && taken.Add(name) ? name : PageName(i + 1);
        }

        static string PageName(int number) => "page" + number.ToString(CultureInfo.InvariantCulture);
    }

    private static string? Cut(string? text) =>
        string.IsNullOrWhiteSpace(text) ? null : text.Length > MaxDescription ? text[..MaxDescription] : text;

    /// <summary>An element's name, description and link (its p:cNvPr), for a deck to edit.</summary>
    private void Describe(SlideElement element, string part, XElement item)
    {
        if (item.Elements().FirstOrDefault(e => e.Name.LocalName.StartsWith("nv", StringComparison.Ordinal))?.Elements().FirstOrDefault(e => e.Name.LocalName == "cNvPr") is not { } properties)
            return;
        element.Name = Cut((string?)properties.Attribute("name"));
        element.Description = Cut((string?)properties.Attribute("descr"));
        element.Link = Cut(Link(part, properties.Element(A + "hlinkClick")));
    }

    /// <summary>Where a click leads: a web address, or "#" and the name of a slide; null for none and for other actions.</summary>
    private string? Link(string part, XElement? click)
    {
        var id = (string?)click?.Attribute(R + "id");
        if (_package.ExternalTarget(part, id) is { } address)
            return address;
        return _package.Target(part, id) is { } slide && _slideNames.TryGetValue(slide, out var name) ? "#" + name : null;
    }

    /// <summary>What a slide's parts share: its layout, master and theme, colours, fonts and theme styles.</summary>
    private sealed class SlideContext
    {
        public required string SlidePart { get; init; }
        public required XElement Slide { get; init; }
        public string? LayoutPart { get; init; }
        public XElement? Layout { get; init; }
        public string? MasterPart { get; init; }
        public XElement? Master { get; init; }
        public required DrawingColors Colors { get; init; }
        public required ThemeFonts Fonts { get; init; }
        public XElement? FormatScheme { get; init; }
        public int Number { get; init; }
    }

    private Slide ReadSlide(string slidePart, XElement slide, int number)
    {
        var layoutPart = _package.TargetOfType(slidePart, "/slideLayout");
        var layout = _package.Part(layoutPart);
        var masterPart = layoutPart is null ? null : _package.TargetOfType(layoutPart, "/slideMaster");
        var master = _package.Part(masterPart);
        var themePart = (masterPart is null ? null : _package.TargetOfType(masterPart, "/theme")) ?? "";
        var theme = Theme(themePart);
        // The master's colour map, unless the layout or the slide overrides it.
        var map = Override(slide) ?? Override(layout) ?? master?.Element(P + "clrMap");
        if (!_mappedColors.TryGetValue((themePart, map), out var colors))
            _mappedColors[(themePart, map)] = colors = theme.Colors.WithMap(map);
        var context = new SlideContext
        {
            SlidePart = slidePart,
            Slide = slide,
            LayoutPart = layoutPart,
            Layout = layout,
            MasterPart = masterPart,
            Master = master,
            Colors = colors,
            Fonts = theme.Fonts,
            FormatScheme = theme.FormatScheme,
            Number = number,
        };

        var (background, backgroundEffects) = Background(context);
        var result = new Slide { Background = background, BackgroundEffects = backgroundEffects };
        var showMaster = Flag(slide.Attribute("showMasterSp"), true) && Flag(layout?.Attribute("showMasterSp"), true);
        if (showMaster && master is not null)
            Elements(context, masterPart!, Tree(master), result.Elements, templates: true, null);
        if (layout is not null)
            Elements(context, layoutPart!, Tree(layout), result.Elements, templates: true, null);
        Elements(context, slidePart, Tree(slide), result.Elements, templates: false, null);
        return result;
    }

    /// <summary>The colours, fonts and format scheme of theme part <paramref name="name"/> ("" = none), read once.</summary>
    private (DrawingColors Colors, ThemeFonts Fonts, XElement? FormatScheme) Theme(string name)
    {
        if (_themes.TryGetValue(name, out var cached))
            return cached;
        var theme = name.Length == 0 ? null : _package.Part(name);
        return _themes[name] = (DrawingColors.FromTheme(theme), ThemeFonts.From(theme), theme?.Descendants(A + "fmtScheme").FirstOrDefault());
    }

    private static XElement? Override(XElement? part) => part?.Element(P + "clrMapOvr")?.Element(A + "overrideClrMapping");

    private static XElement? Tree(XElement part) => part.Element(P + "cSld")?.Element(P + "spTree");

    /// <summary>The first background of slide, layout and master, with its effects; null for white.</summary>
    private (SlideFill? Fill, SlideEffects? Effects) Background(SlideContext context)
    {
        foreach (var (part, name) in new[] { (context.Slide, context.SlidePart), (context.Layout, context.LayoutPart), (context.Master, context.MasterPart) })
        {
            if (part?.Element(P + "cSld")?.Element(P + "bg") is not { } bg || name is null)
                continue;
            if (bg.Element(P + "bgPr") is { } properties)
                return (Fill(context, name, properties, null, null, out _), Effects(context, name, [properties], null));
            if (bg.Element(P + "bgRef") is { } reference)
                return (ThemeFill(context, name, reference), null);
        }
        return default;
    }

    // ───────────────────────── Elements ─────────────────────────

    /// <summary>Reads the children of a shape tree or group into <paramref name="output"/>.</summary>
    /// <param name="templates">The tree is a master's or layout's: its placeholders are templates and are not drawn.</param>
    /// <param name="groupFill">The fill of the group the elements are in (a:grpFill).</param>
    private void Elements(SlideContext context, string part, XElement? tree, List<SlideElement> output, bool templates, SlideFill? groupFill)
    {
        foreach (var item in Unwrapped(part, tree))
        {
            _cancellationToken.ThrowIfCancellationRequested();
            if (++_visits > _maxVisits)
                throw DocumentLimits.Exceeded(
                    $"The slides hold more than {DocumentLimits.Count(_maxVisits)} shapes, counting their layouts' and masters' shapes on every slide.");
            if (templates && Placeholder(item) is not null)
                continue;
            var read = item.Name.LocalName switch
            {
                "sp" or "cxnSp" => Shape(context, part, item, groupFill),
                "pic" => Picture(context, part, item, null),
                "grpSp" => Group(context, part, item, templates, groupFill),
                "graphicFrame" => Frame(context, part, item),
                "contentPart" => Ink(part, item),
                _ => null,
            };
            if (read is not null)
            {
                _budget.Object();
                if (_editable)
                    Describe(read, part, item);
                output.Add(read);
            }
        }
    }

    /// <summary>
    /// The children of a shape tree or group, each mc:AlternateContent replaced by the content of its fallback (newer
    /// kinds of content come with one older readers understand), else of its choice. Unwrapped in a loop, so fallbacks
    /// nested to the XML depth limit take no stack.
    /// </summary>
    private IEnumerable<XElement> Unwrapped(string part, XElement? tree)
    {
        if (tree is null)
            yield break;
        var open = new Stack<IEnumerator<XElement>>();
        open.Push(tree.Elements().GetEnumerator());
        while (open.Count > 0)
        {
            var children = open.Peek();
            if (!children.MoveNext())
            {
                children.Dispose();
                open.Pop();
                continue;
            }
            var element = children.Current;
            if (element.Name.LocalName != "AlternateContent")
            {
                yield return element;
                continue;
            }
            // An Office 2016 chart (chartex) is drawn from its part when ChartReader reads it, else from the fallback
            // picture; Office Math (a14:m) from its choice, where the equations are; ink without a picture from its choice.
            var chosen = ChartReader.ChartExChoice(element) is { } chartEx && ChartExDrawn(part, chartEx.RelationshipId) ? chartEx.Choice
                : MathChoice(element) ?? InkChoice(element)
                  ?? element.Elements().FirstOrDefault(e => e.Name.LocalName == "Fallback") ?? element.Elements().FirstOrDefault(e => e.Name.LocalName == "Choice");
            if (chosen is not null)
                open.Push(chosen.Elements().GetEnumerator());
        }
    }

    /// <summary>The choice of an mc:AlternateContent that needs a14 and holds Office Math (a14:m); null for any other.</summary>
    private static XElement? MathChoice(XElement alternate) =>
        alternate.Elements().FirstOrDefault(e => e.Name.LocalName == "Choice"
                                                && ((string?)e.Attribute("Requires"))?.Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains("a14") == true
                                                && e.Descendants(A14 + "m").Any());

    /// <summary>Whether the Office 2016 chart part <paramref name="id"/> of <paramref name="part"/> is one ChartReader reads.</summary>
    private bool ChartExDrawn(string part, string? id)
    {
        var target = _package.Target(part, id);
        return target is not null && ChartReader.Read(_package.Part(target), DrawingColors.FromTheme(null)).Chart is not null;
    }

    private SlideGroup? Group(SlideContext context, string part, XElement group, bool templates, SlideFill? outerFill)
    {
        using var level = _budget.Enter();
        var properties = group.Element(P + "grpSpPr") ?? group.Element(Dsp + "grpSpPr");
        var xfrm = properties?.Element(A + "xfrm");
        var result = new SlideGroup();
        Place(result, xfrm);
        var childOffset = xfrm?.Element(A + "chOff");
        var childSize = xfrm?.Element(A + "chExt");
        result.ChildBounds = childSize is null
            ? result.Bounds
            : SKRect.Create(Points(Number(childOffset?.Attribute("x"))), Points(Number(childOffset?.Attribute("y"))),
                Points(Number(childSize.Attribute("cx"))), Points(Number(childSize.Attribute("cy"))));
        result.Effects = Effects(context, part, EffectElement(properties), null);
        var fill = Fill(context, part, properties, null, outerFill, out _) ?? outerFill;
        Elements(context, part, group, result.Children, templates, fill);
        return result;
    }

    /// <summary>Sets an element's box, rotation and mirroring from an a:xfrm.</summary>
    private static void Place(SlideElement element, XElement? xfrm)
    {
        var offset = xfrm?.Element(A + "off");
        var size = xfrm?.Element(A + "ext");
        element.Bounds = SKRect.Create(Points(Number(offset?.Attribute("x"))), Points(Number(offset?.Attribute("y"))),
            Math.Max(0, Points(Number(size?.Attribute("cx")))), Math.Max(0, Points(Number(size?.Attribute("cy")))));
        element.Rotation = (float)(Number(xfrm?.Attribute("rot")) / 60000 % 360);
        element.FlipHorizontal = Flag(xfrm?.Attribute("flipH"));
        element.FlipVertical = Flag(xfrm?.Attribute("flipV"));
    }

    /// <summary>The p:ph of a shape, picture or frame, if it is a placeholder.</summary>
    private static XElement? Placeholder(XElement element) =>
        element.Elements().FirstOrDefault(e => e.Name.LocalName.StartsWith("nv", StringComparison.Ordinal))?.Element(P + "nvPr")?.Element(P + "ph");

    /// <summary>
    /// The layout's and master's versions of a slide placeholder: by index, else by type (ctrTitle ↔ title, subTitle,
    /// obj and untyped ↔ body); the layout's own placeholder finds the master's by type.
    /// </summary>
    private (XElement? Layout, XElement? Master) Inherited(SlideContext context, string part, XElement? ph)
    {
        if (ph is null || part == context.MasterPart)
            return (null, null);
        var type = Kind((string?)ph.Attribute("type"));
        var index = (string?)ph.Attribute("idx");

        XElement? Find(XElement? owner, string type, string? index, bool byIndex)
        {
            if (owner is null)
                return null;
            var placeholders = PlaceholdersOf(owner);
            if (byIndex && index is not null && placeholders.ByIndex.TryGetValue(index, out var byIdx))
                return byIdx;
            return placeholders.ByKind.GetValueOrDefault(type);
        }

        var layout = part == context.SlidePart ? Find(context.Layout, type, index, byIndex: true) : null;
        var masterType = layout is not null && Placeholder(layout) is { } layoutPh ? Kind((string?)layoutPh.Attribute("type")) : type;
        return (layout, Find(context.Master, masterType, null, byIndex: false));
    }

    /// <summary>The first placeholder of each index and of each kind in a layout's or master's shape tree.</summary>
    private sealed class Placeholders
    {
        public Dictionary<string, XElement> ByIndex { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, XElement> ByKind { get; } = new(StringComparer.Ordinal);
    }

    /// <summary>The placeholders of <paramref name="owner"/> (a layout or master), gathered once.</summary>
    private Placeholders PlaceholdersOf(XElement owner)
    {
        if (_placeholders.TryGetValue(owner, out var cached))
            return cached;
        var result = new Placeholders();
        foreach (var candidate in Tree(owner)?.Elements() ?? [])
        {
            if (candidate.Name.LocalName is not ("sp" or "pic" or "graphicFrame") || Placeholder(candidate) is not { } ph)
                continue;
            if ((string?)ph.Attribute("idx") is { } index)
                result.ByIndex.TryAdd(index, candidate);
            result.ByKind.TryAdd(Kind((string?)ph.Attribute("type")), candidate);
        }
        return _placeholders[owner] = result;
    }

    /// <summary>A placeholder type as the master's text styles group them.</summary>
    private static string Kind(string? type) => type switch
    {
        "ctrTitle" or "title" => "title",
        null or "" or "obj" or "subTitle" or "body" => "body",
        _ => type,
    };

    /// <summary>A shape's properties: p:spPr, or dsp:spPr in a SmartArt drawing.</summary>
    private static XElement? Properties(XElement element) =>
        element.Element(P + "spPr") ?? element.Element(Dsp + "spPr");

    // ───────────────────────── Shapes ─────────────────────────

    private SlideShape? Shape(SlideContext context, string part, XElement shape, SlideFill? groupFill)
    {
        var ph = Placeholder(shape);
        var (layoutPh, masterPh) = Inherited(context, part, ph);
        var chain = new[] { shape, layoutPh, masterPh }.OfType<XElement>().ToList();
        var xfrm = chain.Select(e => Properties(e)?.Element(A + "xfrm")).FirstOrDefault(x => x?.Element(A + "ext") is not null);
        if (xfrm is null)
            return null;
        var result = new SlideShape();
        Place(result, xfrm);

        var properties = Properties(shape);
        var style = shape.Element(P + "style") ?? shape.Element(Dsp + "style");
        var geometry = Geometry(chain.Select(Properties).OfType<XElement>(), result.Bounds);
        result.Paths = geometry.Paths;
        result.Preset = Preset(chain.Select(Properties).OfType<XElement>());

        // A fill or line of the shape's own, else of the placeholder it inherits from, else of its theme style.
        SlideFill? fill = null;
        var specified = false;
        foreach (var owner in chain)
        {
            fill = Fill(context, part, Properties(owner), null, groupFill, out specified);
            if (specified)
                break;
        }
        if (!specified && style?.Element(A + "fillRef") is { } fillRef)
            fill = ThemeFill(context, part, fillRef);
        result.Fill = fill;
        result.Line = Line(context, part, chain.Select(e => Properties(e)?.Element(A + "ln")).OfType<XElement>().ToList(), style?.Element(A + "lnRef"));
        result.Effects = Effects(context, part, chain.Select(Properties), style);
        result.ThreeD = ThreeD(context, chain.Select(Properties), style);

        var body = shape.Element(P + "txBody") ?? shape.Element(Dsp + "txBody");
        if (body is not null)
        {
            var textArea = geometry.TextRect;
            // SmartArt drawings keep the text's own box (dsp:txXfrm) in the drawing's coordinates.
            if (shape.Element(Dsp + "txXfrm") is { } textXfrm)
            {
                var offset = textXfrm.Element(A + "off");
                var size = textXfrm.Element(A + "ext");
                textArea = SKRect.Create(Points(Number(offset?.Attribute("x"))) - result.Bounds.Left, Points(Number(offset?.Attribute("y"))) - result.Bounds.Top,
                    Points(Number(size?.Attribute("cx"))), Points(Number(size?.Attribute("cy"))));
            }
            var frame = TextFrame(context, part, body, ph, layoutPh, masterPh, style?.Element(A + "fontRef"));
            if (frame is not null)
            {
                frame.Area = textArea;
                result.Text = frame;
            }
        }
        if (result.Fill is null && result.Line is null && result.Text is null)
            return null;
        return result;
    }

    private SlideShape? Picture(SlideContext context, string part, XElement picture, SKRect? frame)
    {
        var ph = Placeholder(picture);
        var (layoutPh, masterPh) = Inherited(context, part, ph);
        var chain = new[] { picture, layoutPh, masterPh }.OfType<XElement>().ToList();
        var result = new SlideShape { IsPicture = true };
        if (frame is { } area)
        {
            result.Bounds = area;
        }
        else
        {
            var xfrm = chain.Select(e => Properties(e)?.Element(A + "xfrm")).FirstOrDefault(x => x?.Element(A + "ext") is not null);
            if (xfrm is null)
                return null;
            Place(result, xfrm);
        }
        var blipFill = picture.Element(P + "blipFill") ?? picture.Element(A + "blipFill");
        if (blipFill is null || PictureFill(context, part, blipFill) is not { } fill)
            return null;
        result.Fill = fill;
        result.Paths = Geometry(chain.Select(Properties).OfType<XElement>(), result.Bounds).Paths;
        var style = picture.Element(P + "style");
        result.Line = Line(context, part, chain.Select(e => Properties(e)?.Element(A + "ln")).OfType<XElement>().ToList(), style?.Element(A + "lnRef"));
        result.Effects = Effects(context, part, chain.Select(Properties), style);
        result.ThreeD = ThreeD(context, chain.Select(Properties), style);
        return result;
    }

    /// <summary>A graphic frame: a table, SmartArt (its stored drawing), or the picture of an OLE object or chart.</summary>
    private SlideElement? Frame(SlideContext context, string part, XElement frame)
    {
        var xfrm = frame.Element(P + "xfrm");
        var data = frame.Element(A + "graphic")?.Element(A + "graphicData");
        if (xfrm is null || data is null)
            return null;
        var uri = (string?)data.Attribute("uri") ?? "";
        if (data.Element(A + "tbl") is { } table)
            return Table(context, part, table, xfrm);
        if (uri.EndsWith("/diagram", StringComparison.Ordinal))
            return SmartArt(context, part, data, xfrm);
        if ((uri.EndsWith("/chart", StringComparison.Ordinal) || uri.EndsWith("/chartex", StringComparison.Ordinal)) && Chart(context, part, data, xfrm) is { } chart)
            return chart;
        // An OLE object, chart or other content with a picture of it (p:oleObj/p:pic, or a fallback picture).
        if (data.Descendants(P + "pic").FirstOrDefault() is { } picture)
        {
            var placed = new SlideShape();
            Place(placed, xfrm);
            return Picture(context, part, picture, placed.Bounds);
        }
        return null;
    }

    /// <summary>A chart drawn from its chart part, as a picture-filled shape that carries the chart; null when ChartReader doesn't draw it.</summary>
    private SlideShape? Chart(SlideContext context, string part, XElement data, XElement xfrm)
    {
        var target = _package.Target(part, (string?)(data.Element(ChartReader.C + "chart") ?? data.Element(ChartReader.Cx + "chart"))?.Attribute(R + "id"));
        if (ChartReader.Read(target is null ? null : _package.Part(target), context.Colors, context.Fonts.Minor.Latin).Chart is not { } chart)
            return null;
        _charts.Charge(chart);
        var shape = new SlideShape { IsPicture = true, Chart = chart };
        Place(shape, xfrm);
        var (width, height) = (shape.Bounds.Width, shape.Bounds.Height);
        shape.Fill = new PictureFill(new SlideImage(() => ChartPicture.Png(chart, width, height) ?? []), SKRect.Empty, SKRect.Empty);
        shape.Paths = Geometry([], shape.Bounds).Paths;
        return shape;
    }

    /// <summary>
    /// SmartArt as the drawing PowerPoint stores with it (the data part's dsp:dataModelExt names it), in the frame's
    /// coordinates; null when there is none.
    /// </summary>
    private SlideGroup? SmartArt(SlideContext context, string part, XElement data, XElement xfrm)
    {
        var drawingPart = _package.DiagramDrawing(part, data);
        // A drawing that holds a frame of itself (or of a drawing that holds it) is drawn once, not inside itself.
        if (drawingPart is null || _drawings.Contains(drawingPart) || _package.Part(drawingPart)?.Element(Dsp + "spTree") is not { } tree)
            return null;
        using var level = _budget.Enter();
        var group = new SlideGroup();
        Place(group, xfrm);
        group.ChildBounds = SKRect.Create(0, 0, group.Bounds.Width, group.Bounds.Height);
        _drawings.Add(drawingPart);
        try
        {
            Elements(context, drawingPart, tree, group.Children, templates: false, null);
        }
        finally
        {
            _drawings.Remove(drawingPart);
        }
        return group;
    }

    // ───────────────────────── Geometry ─────────────────────────

    /// <summary>The geometry of the first properties that have one (prstGeom or custGeom); a rectangle by default.</summary>
    private GeometryResult Geometry(IEnumerable<XElement> properties, SKRect bounds)
    {
        var width = bounds.Width * EmuPerPoint;
        var height = bounds.Height * EmuPerPoint;
        foreach (var owner in properties)
        {
            if (owner.Element(A + "prstGeom") is { } preset)
            {
                var definition = PresetShapes.Find((string?)preset.Attribute("prst")) ?? PresetShapes.Find("rect")!;
                return ShapeGeometry.Evaluate(definition, width, height, Adjust(preset.Element(A + "avLst")), 1 / EmuPerPoint);
            }
            if (owner.Element(A + "custGeom") is { } custom)
            {
                // Read once, but counted at every use: a layout's geometry is drawn again for each shape inheriting it.
                var (definition, cost) = Custom(custom);
                Charge(cost);
                return ShapeGeometry.Evaluate(definition, width, height, null, 1 / EmuPerPoint);
            }
        }
        return ShapeGeometry.Evaluate(PresetShapes.Find("rect")!, width, height, null, 1 / EmuPerPoint);
    }

    /// <summary>The preset <see cref="Geometry"/> takes, with the adjust values the file gives; null for custom geometry and names Filee doesn't know.</summary>
    private static SlidePreset? Preset(IEnumerable<XElement> properties)
    {
        if (properties.FirstOrDefault(p => p.Element(A + "prstGeom") is not null || p.Element(A + "custGeom") is not null)?.Element(A + "prstGeom") is not { } preset
            || (string?)preset.Attribute("prst") is not { } name || !PresetShapes.Known(name))
            return null;
        return Preset(name, preset);
    }

    /// <summary>A preset (a shape or a text warp) with the adjust values its element gives.</summary>
    /// <summary>A named geometry or text warp with the adjust values of its a:avLst.</summary>
    internal static SlidePreset Preset(string name, XElement preset)
    {
        var adjust = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var (guide, formula) in Adjust(preset.Element(A + "avLst")) ?? [])
        {
            if (formula.StartsWith("val ", StringComparison.Ordinal) && double.TryParse(formula.AsSpan(4), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value))
                adjust[guide] = value;
        }
        return new SlidePreset(name, adjust.Count > 0 ? adjust : null);
    }

    private static Dictionary<string, string>? Adjust(XElement? list)
    {
        if (list is null || !list.HasElements)
            return null;
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var guide in list.Elements(A + "gd").Take(ShapeGeometry.MaxGuides))
        {
            if ((string?)guide.Attribute("name") is { } name && (string?)guide.Attribute("fmla") is { } formula)
                result[name] = formula;
        }
        return result;
    }

    /// <summary>Counts <paramref name="cost"/> path commands against <see cref="MaxDeckCommands"/>.</summary>
    private void Charge(long cost)
    {
        if ((_commands += cost) > MaxDeckCommands)
            throw DocumentLimits.Exceeded($"The presentation's drawings have more than {DocumentLimits.Count(MaxDeckCommands)} path commands.");
    }

    /// <summary>
    /// Custom geometry (a:custGeom) as a definition, read once per element, with what one use of it costs: its path
    /// commands and one more per path. Paths without commands draw nothing and are left out.
    /// </summary>
    private (GeometryDefinition Definition, int Cost) Custom(XElement custom)
    {
        if (_customGeometry.TryGetValue(custom, out var cached))
            return cached;
        var definition = new GeometryDefinition();
        var cost = 0;
        foreach (var (list, target) in new[] { ("avLst", definition.Adjust), ("gdLst", definition.Guides) })
        {
            foreach (var guide in custom.Element(A + list)?.Elements(A + "gd").Take(ShapeGeometry.MaxGuides) ?? [])
                target.Add(((string?)guide.Attribute("name") ?? "", (string?)guide.Attribute("fmla") ?? ""));
        }
        if (custom.Element(A + "rect") is { } rect)
            definition.TextRect = ((string?)rect.Attribute("l") ?? "l", (string?)rect.Attribute("t") ?? "t", (string?)rect.Attribute("r") ?? "r", (string?)rect.Attribute("b") ?? "b");
        foreach (var path in custom.Element(A + "pathLst")?.Elements(A + "path") ?? [])
        {
            var commands = new List<GeometryCommand>();
            foreach (var command in path.Elements())
            {
                // One use would already pass the deck's limit: refused before more is read.
                if (_commands + cost + commands.Count >= MaxDeckCommands)
                    Charge(MaxDeckCommands + 1L);
                var points = command.Elements(A + "pt").Take(MaxCommandPoints).SelectMany(p => new[] { (string?)p.Attribute("x") ?? "0", (string?)p.Attribute("y") ?? "0" }).ToArray();
                switch (command.Name.LocalName)
                {
                    case "moveTo":
                        commands.Add(new GeometryCommand('M', points));
                        break;
                    case "lnTo":
                        commands.Add(new GeometryCommand('L', points));
                        break;
                    case "quadBezTo":
                        commands.Add(new GeometryCommand('Q', points));
                        break;
                    case "cubicBezTo":
                        commands.Add(new GeometryCommand('C', points));
                        break;
                    case "arcTo":
                        commands.Add(new GeometryCommand('A', [(string?)command.Attribute("wR") ?? "0", (string?)command.Attribute("hR") ?? "0",
                            (string?)command.Attribute("stAng") ?? "0", (string?)command.Attribute("swAng") ?? "0"]));
                        break;
                    case "close":
                        commands.Add(new GeometryCommand('Z', []));
                        break;
                }
            }
            if (commands.Count == 0)
                continue;
            cost += commands.Count + 1;
            definition.Paths.Add(new GeometryPathDefinition(Number(path.Attribute("w")), Number(path.Attribute("h")),
                ShapeGeometry.FillMode((string?)path.Attribute("fill")), Flag(path.Attribute("stroke"), true), commands));
        }
        return _customGeometry[custom] = (definition, cost);
    }

    // ───────────────────────── Fills ─────────────────────────

    /// <summary>
    /// The fill among the children of <paramref name="owner"/> (spPr, bgPr, tcPr ...): null for noFill or none;
    /// <paramref name="specified"/> tells whether the owner has a fill element at all.
    /// </summary>
    /// <param name="placeholder">The colour of a theme style reference (phClr).</param>
    private SlideFill? Fill(SlideContext context, string part, XElement? owner, SKColor? placeholder, SlideFill? groupFill, out bool specified)
    {
        foreach (var element in owner?.Elements() ?? [])
        {
            if (FillOf(context, part, element, placeholder, groupFill, out var fill))
            {
                specified = true;
                return fill;
            }
        }
        specified = false;
        return null;
    }

    /// <summary>The fill <paramref name="element"/> gives (null for noFill); false when it is no fill element.</summary>
    private bool FillOf(SlideContext context, string part, XElement element, SKColor? placeholder, SlideFill? groupFill, out SlideFill? fill)
    {
        fill = null;
        switch (element.Name.LocalName)
        {
            case "noFill":
                return true;
            case "solidFill":
                fill = context.Colors.Color(element, placeholder) is { } color ? new SolidFill(color) : null;
                return true;
            case "gradFill":
                fill = Gradient(context.Colors, element, placeholder);
                return true;
            case "blipFill":
                fill = PictureFill(context, part, element);
                return true;
            case "pattFill":
                fill = new PatternFill((string?)element.Attribute("prst") ?? "pct5",
                    context.Colors.Color(element.Element(A + "fgClr"), placeholder) ?? SKColors.Black,
                    context.Colors.Color(element.Element(A + "bgClr"), placeholder) ?? SKColors.White);
                return true;
            case "grpFill":
                fill = groupFill;
                return true;
            default:
                return false;
        }
    }

    /// <summary>An a:gradFill; null without stops.</summary>
    internal static GradientFill? Gradient(DrawingColors colors, XElement gradient, SKColor? placeholder)
    {
        var stops = gradient.Element(A + "gsLst")?.Elements(A + "gs").Take(MaxGradientStops)
            .Select(gs => new GradientStop((float)Math.Clamp(Number(gs.Attribute("pos")) / 100000, 0, 1), colors.Color(gs, placeholder) ?? SKColors.Black))
            .OrderBy(s => s.Position)
            .ToList() ?? [];
        if (stops.Count == 0)
            return null;
        if (stops.Count == 1)
            stops.Add(stops[0] with { Position = 1 });
        var rotate = Flag(gradient.Attribute("rotWithShape"), true);
        if (gradient.Element(A + "path") is { } path)
        {
            var focus = path.Element(A + "fillToRect");
            var rect = new SKRect((float)(Number(focus?.Attribute("l")) / 100000), (float)(Number(focus?.Attribute("t")) / 100000),
                (float)(Number(focus?.Attribute("r")) / 100000), (float)(Number(focus?.Attribute("b")) / 100000));
            var shape = (string?)path.Attribute("path") == "circle" ? GradientShape.Circle : GradientShape.Rectangle;
            return new GradientFill(stops, shape, 0, false, rect, rotate);
        }
        var linear = gradient.Element(A + "lin");
        return new GradientFill(stops, GradientShape.Linear, (float)(Number(linear?.Attribute("ang")) / 60000), Flag(linear?.Attribute("scaled")),
            SKRect.Empty, rotate);
    }

    /// <summary>A picture fill (a:blipFill / p:blipFill); null when the picture is missing or can't be drawn.</summary>
    private PictureFill? PictureFill(SlideContext context, string part, XElement blipFill)
    {
        var blip = blipFill.Element(A + "blip");
        var target = _package.Target(part, (string?)blip?.Attribute(R + "embed"));
        if (_package.Bytes(target) is not { } bytes || !SlideImages.CanDraw(bytes, _package.Limits))
            return null;
        return PictureFill(blipFill, bytes, context.Colors, 96);
    }

    /// <summary>A picture fill with its crop, fill rectangle or tiles and recolouring, for a picture that can be drawn.</summary>
    /// <param name="dpi">The picture's pixels per inch, which give tiles their size.</param>
    internal static PictureFill PictureFill(XElement blipFill, byte[] bytes, DrawingColors colors, double dpi)
    {
        static SKRect Insets(XElement? rect) => rect is null ? SKRect.Empty
            : new SKRect((float)(Number(rect.Attribute("l")) / 100000), (float)(Number(rect.Attribute("t")) / 100000),
                (float)(Number(rect.Attribute("r")) / 100000), (float)(Number(rect.Attribute("b")) / 100000));
        PictureTile? tile = null;
        if (blipFill.Element(A + "tile") is { } t)
            tile = new PictureTile(Points(Number(t.Attribute("tx"))), Points(Number(t.Attribute("ty"))), (float)(Number(t.Attribute("sx"), 100000) / 100000 * 96 / dpi),
                (float)(Number(t.Attribute("sy"), 100000) / 100000 * 96 / dpi), (string?)t.Attribute("flip") is "x" or "xy", (string?)t.Attribute("flip") is "y" or "xy",
                (string?)t.Attribute("algn") ?? "tl");
        return new PictureFill(new SlideImage(bytes), Insets(blipFill.Element(A + "srcRect")), Insets(blipFill.Element(A + "stretch")?.Element(A + "fillRect")),
            tile, blipFill.Element(A + "blip") is { } blip ? Effects(colors, blip) : null);
    }

    /// <summary>Recolouring of a picture (a:blip children).</summary>
    private static PictureEffects? Effects(DrawingColors colors, XElement blip)
    {
        var effects = PictureEffects.None;
        foreach (var effect in blip.Elements())
        {
            effects = effect.Name.LocalName switch
            {
                "alphaModFix" => effects with { Alpha = (float)Math.Clamp(Number(effect.Attribute("amt"), 100000) / 100000, 0, 1) },
                "grayscl" => effects with { Grayscale = true },
                "biLevel" => effects with { BiLevel = (float)Math.Clamp(Number(effect.Attribute("thresh"), 50000) / 100000, 0, 1) },
                "duotone" when effect.Elements().ToList() is [var dark, var light] =>
                    effects with { Duotone = (colors.Color(new XElement("c", dark)) ?? SKColors.Black, colors.Color(new XElement("c", light)) ?? SKColors.White) },
                "lum" => effects with
                {
                    Brightness = (float)Math.Clamp(Number(effect.Attribute("bright")) / 100000, -1, 1),
                    Contrast = (float)Math.Clamp(Number(effect.Attribute("contrast")) / 100000, -1, 1),
                },
                _ => effects,
            };
        }
        return effects.IsNone ? null : effects;
    }

    /// <summary>A theme fill style by reference (fillRef idx 1–3, bgRef idx 1001–1003) in the reference's colour.</summary>
    private SlideFill? ThemeFill(SlideContext context, string part, XElement reference)
    {
        var index = (int)Number(reference.Attribute("idx"));
        var color = context.Colors.Color(reference);
        var list = index >= 1001 ? "bgFillStyleLst" : "fillStyleLst";
        var position = index >= 1001 ? index - 1001 : index - 1;
        if (index == 0 || index == 1000)
            return null;
        var style = context.FormatScheme?.Element(A + list)?.Elements().ElementAtOrDefault(position);
        if (style is null)
            return color is { } c ? new SolidFill(c) : null;
        // The style itself, not a copy of it: one theme style serves every shape that refers to it.
        FillOf(context, part, style, color, null, out var fill);
        return fill;
    }

    // ───────────────────────── Lines ─────────────────────────

    /// <summary>
    /// A line from the a:ln elements of the shape and the placeholders it inherits from (the first that says wins, per
    /// property) over the theme line style it references; null when it has no fill.
    /// </summary>
    private SlideLine? Line(SlideContext context, string part, List<XElement> lines, XElement? reference)
    {
        var chain = new List<XElement>(lines);
        SKColor? placeholder = null;
        if (reference is not null && (int)Number(reference.Attribute("idx")) is >= 1 and var index
            && context.FormatScheme?.Element(A + "lnStyleLst")?.Elements(A + "ln").ElementAtOrDefault(index - 1) is { } themeLine)
        {
            chain.Add(themeLine);
            placeholder = context.Colors.Color(reference);
        }
        if (chain.Count == 0)
            return null;

        SlideFill? fill = null;
        var specified = false;
        foreach (var line in chain)
        {
            fill = Fill(context, part, line, placeholder, null, out specified);
            if (specified)
                break;
        }
        if (!specified && reference is not null && placeholder is null && context.Colors.Color(reference) is { } refColor && Number(reference.Attribute("idx")) > 0)
            fill = new SolidFill(refColor);
        if (fill is null)
            return null;

        string? Attribute(string name) => chain.Select(l => (string?)l.Attribute(name)).FirstOrDefault(v => v is not null);
        XElement? Child(string name) => chain.Select(l => l.Element(A + name)).FirstOrDefault(e => e is not null);
        var width = Points(double.TryParse(Attribute("w"), NumberStyles.Float, CultureInfo.InvariantCulture, out var w) && double.IsFinite(w) ? Math.Clamp(w, 0, 20116800) : 9525);

        float[]? dash = null;
        var dashElement = chain.Select(l => l.Element(A + "prstDash") ?? l.Element(A + "custDash")).FirstOrDefault(e => e is not null);
        if (dashElement?.Name.LocalName == "custDash")
            dash = [.. dashElement.Elements(A + "ds").SelectMany(ds => new[] { (float)(Number(ds.Attribute("d")) / 100000), (float)(Number(ds.Attribute("sp")) / 100000) }).Take(64)];
        else if ((string?)dashElement?.Attribute("val") is { } preset)
            dash = Dash(preset);
        if (dash is { Length: 0 } || dash?.Any(d => d < 0) == true || dash?.Sum() <= 0)
            dash = null;

        var join = chain.Select(l => l.Elements().FirstOrDefault(e => e.Name.LocalName is "round" or "bevel" or "miter")).FirstOrDefault(e => e is not null)?.Name.LocalName switch
        {
            "bevel" => SKStrokeJoin.Bevel,
            "miter" => SKStrokeJoin.Miter,
            _ => SKStrokeJoin.Round,
        };
        return new SlideLine(fill, width, dash,
            Attribute("cap") switch
            {
                "rnd" => SKStrokeCap.Round,
                "sq" => SKStrokeCap.Square,
                _ => SKStrokeCap.Butt,
            },
            join, End(Child("headEnd")), End(Child("tailEnd")),
            Attribute("cmpd") switch
            {
                "dbl" => LineCompound.Double,
                "thickThin" => LineCompound.ThickThin,
                "thinThick" => LineCompound.ThinThick,
                "tri" => LineCompound.Triple,
                _ => LineCompound.Single,
            });
    }

    /// <summary>DrawingML's preset dashes as multiples of the line width.</summary>
    private static float[]? Dash(string preset) => preset switch
    {
        "dot" => [1, 3],
        "dash" => [4, 3],
        "lgDash" => [8, 3],
        "dashDot" => [4, 3, 1, 3],
        "lgDashDot" => [8, 3, 1, 3],
        "lgDashDotDot" => [8, 3, 1, 3, 1, 3],
        "sysDot" => [1, 1],
        "sysDash" => [3, 1],
        "sysDashDot" => [3, 1, 1, 1],
        "sysDashDotDot" => [3, 1, 1, 1, 1, 1],
        _ => null,
    };

    internal static LineEnd End(XElement? end)
    {
        var kind = (string?)end?.Attribute("type") switch
        {
            "triangle" => LineEndKind.Triangle,
            "stealth" => LineEndKind.Stealth,
            "diamond" => LineEndKind.Diamond,
            "oval" => LineEndKind.Oval,
            "arrow" => LineEndKind.Arrow,
            _ => LineEndKind.None,
        };
        static float Size(string? value) => value switch
        {
            "sm" => 2,
            "lg" => 5,
            _ => 3,
        };
        return kind == LineEndKind.None ? LineEnd.None : new LineEnd(kind, Size((string?)end!.Attribute("w")), Size((string?)end.Attribute("len")));
    }
}
