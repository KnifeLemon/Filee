// An ODF presentation read to be written as another deck (PptxDeckWriter) rather than drawn, what a picture of the
// slides doesn't need:
//
// - Every page, hidden ones marked; the page's name; its speaker notes (presentation:notes, the frame of class notes)
//   as lines of text.
// - The master a page is on, read once: its background, its own shapes, and its title, outline, subtitle, footer, date
//   and slide number placeholders with the look of each text level (the master's presentation styles, "<master>-title",
//   "<master>-outline1" ... "-outline9"), so the writer can say it once. The page then holds its own shapes, before them the
//   footer, date and number the page shows, and empty title, outline and subtitle placeholders.
// - Which placeholder a shape is (presentation:class), names (draw:name), descriptions (svg:title, svg:desc), links
//   around shapes (draw:a) and of a click on one (presentation:event-listener show), and the shapes a connector joins
//   (draw:start-shape, draw:end-shape).
// - Animations and slide transitions, which the model doesn't have, are counted for the note and named by the check.
//
// Pictures' crops (fo:clip), mirroring (style:mirror) and colour changes (draw:image-opacity, draw:color-mode,
// draw:luminance, draw:contrast), read for drawing too, are here as well.

using System.Xml.Linq;
using Filee.Engines.Documents;
using Filee.Engines.Hwp.Hwpx;
using Filee.Engines.Hwp.Hwpx.Odt;
using Filee.Engines.Slides;
using SkiaSharp;
using OdfNames = Filee.Engines.Hwp.Hwpx.Odt.Odf;

namespace Filee.Engines.Odf.Draw;

internal sealed partial class OdfDrawReader
{
    private static readonly XNamespace Animation = "urn:oasis:names:tc:opendocument:xmlns:animation:1.0";
    private static readonly XNamespace Smil = "urn:oasis:names:tc:opendocument:xmlns:smil-compatible:1.0";
    private static readonly XNamespace Xml = XNamespace.Xml;

    /// <summary>Characters of a name or description kept.</summary>
    private const int MaxDescription = 1024;

    /// <summary>Text levels of an outline placeholder (DrawingML has nine).</summary>
    private const int OutlineLevels = 9;

    /// <summary>Animation elements that do something; the others only hold them.</summary>
    private static readonly HashSet<string> Effective =
        ["animate", "set", "animateMotion", "animateColor", "animateTransform", "transitionFilter", "audio", "command"];

    private readonly Dictionary<XElement, SlideMaster> _masters = new(ReferenceEqualityComparer.Instance);

    /// <summary>The shapes of the page being read by their id, and its connectors with the ids they join.</summary>
    private readonly Dictionary<string, SlideShape> _byId = new(StringComparer.Ordinal);

    private readonly List<(SlideShape Connector, string? Start, string? End)> _joins = [];

    private Slide EditablePage(XElement page, OdfProps pageProps, PageContext context)
    {
        var master = Master(context);
        var slide = new Slide
        {
            Name = Cut(Attr(page, Draw + "name")),
            Master = master,
            ShowsMaster = pageProps[Presentation + "background-objects-visible"] != "false",
        };
        if (OwnBackground(pageProps))
            slide.Background = _styles.Fill(pageProps, solid: false);
        else if (pageProps[Presentation + "background-visible"] != "false")
            slide.Background = master.Background;

        if (pageProps[Smil + "type"] is not null || pageProps[Presentation + "transition-style"] is { } style && style != "none"
            || pageProps[Presentation + "transition-type"] == "automatic"
            || page.Descendants().Any(e => e.Name.Namespace == Animation && Effective.Contains(e.Name.LocalName))
            || page.Element(Presentation + "animations")?.HasElements == true)
            Unsupported("animations and slide transitions", "animations", page);

        _byId.Clear();
        _joins.Clear();
        // The footer, date and number this page shows stand behind its shapes, as the master's do.
        if (context.Master is { } source && slide.ShowsMaster)
            Elements(source.Elements().Where(e => Attr(e, Presentation + "class") is { } c && !TemplateClasses.Contains(c)), slide.Elements, context, OdfScope.Styles, onMaster: true);
        Elements(page.Elements(), slide.Elements, context, OdfScope.Content, onMaster: false);
        foreach (var (connector, start, end) in _joins)
        {
            var (from, to) = (start is null ? null : _byId.GetValueOrDefault(start), end is null ? null : _byId.GetValueOrDefault(end));
            if (from is not null || to is not null)
                connector.Connection = new SlideConnection(from, to);
        }
        slide.Notes = Notes(page, context);
        return slide;
    }

    // ───────────────────────── Masters ─────────────────────────

    /// <summary>The master of a page, read once.</summary>
    private SlideMaster Master(PageContext context)
    {
        var key = context.Master ?? _package.Content;
        if (_masters.TryGetValue(key, out var known))
            return known;
        var props = OdfGraphicStyles.Props(_styles.Chain("drawing-page", Attr(context.Master, Draw + "style-name"), OdfScope.Styles, false), "drawing-page-properties");
        var master = new SlideMaster
        {
            Name = Cut(Attr(context.Master, Style + "display-name") ?? context.MasterName?.Replace("_20_", " ", StringComparison.Ordinal)),
            Background = _styles.Fill(props, solid: false),
        };
        // The master on its own: no page to show a footer, date or number on.
        var alone = new PageContext { Number = context.Number, Count = context.Count, MasterName = context.MasterName, Master = context.Master };
        if (context.Master is not null)
            Elements(context.Master.Elements(), master.Elements, alone, OdfScope.Styles, onMaster: true);
        foreach (var (kind, name, style) in new[]
                 {
                     (PlaceholderKind.Title, "title", "-title"), (PlaceholderKind.Body, "outline", "-outline1"), (PlaceholderKind.Subtitle, "subtitle", "-subtitle"),
                     (PlaceholderKind.DateTime, "date-time", null), (PlaceholderKind.Footer, "footer", null), (PlaceholderKind.SlideNumber, "page-number", null),
                 })
        {
            if (Placeholder(kind, name, style, alone) is { } placeholder)
                master.Placeholders.Add(placeholder);
        }
        return _masters[key] = master;
    }

    /// <summary>
    /// The master's placeholder of a class: its box, frame settings and the look of its text levels; from its style
    /// alone when the master has the style but no such placeholder, null when it has neither.
    /// </summary>
    private SlidePlaceholder? Placeholder(PlaceholderKind kind, string name, string? style, PageContext context)
    {
        var element = MasterPlaceholder(context, name);
        List<XElement> chain;
        if (element is not null)
        {
            chain = StyleChain(element, context, OdfScope.Styles);
        }
        else
        {
            var named = style is null || context.MasterName is null ? [] : _styles.Chain("presentation", context.MasterName + style, OdfScope.Styles, false);
            if (named.Count == 0)
                return null;
            chain = [.. _styles.Chain("graphic", null, OdfScope.Styles, withDefault: true), .. named];
        }
        var props = OdfGraphicStyles.Props(chain, "graphic-properties");
        var outline = kind == PlaceholderKind.Body;
        var state = new FrameState
        {
            Chain = chain,
            Context = context,
            Scope = OdfScope.Styles,
            Outline = outline,
            TextStyle = Attr(element, Draw + "text-style-name"),
            ListStyle = props.Child(Text + "list-style"),
        };
        var levels = new List<SlideTextLevel>();
        for (var level = 0; level < (outline ? OutlineLevels : 1); level++)
        {
            // As a paragraph of that level without a style of its own reads; the outline's are items of its list.
            var sample = new XElement(Text + "p");
            var definition = outline ? Definition(state.ListStyle, level) : null;
            var paragraph = Paragraph(sample, state, level, null, LevelIndent(definition));
            if (definition is not null && Label(definition, Base(state, level).Text, state, level, null, hasText: true) is var (mark, format))
                paragraph.Inlines.AddRange([new HText(mark, format), (paragraph.Format.FirstLine ?? 0) < 0 ? new HTab(format) : new HText(" ", format)]);
            levels.Add(new SlideTextLevel(paragraph));
        }
        var place = element?.Attribute(Svg + "width") is null ? null : Place(element, context);
        return new SlidePlaceholder(kind, place is { Rotation: 0 } box ? box.Bounds : null, NewFrame(props), levels);
    }

    // ───────────────────────── Elements ─────────────────────────

    private static PlaceholderKind? Kind(string? placeholder) => placeholder switch
    {
        "title" => PlaceholderKind.Title,
        "outline" => PlaceholderKind.Body,
        "subtitle" => PlaceholderKind.Subtitle,
        "footer" => PlaceholderKind.Footer,
        "date-time" => PlaceholderKind.DateTime,
        "page-number" => PlaceholderKind.SlideNumber,
        _ => null,
    };

    /// <summary>An element's name, description, link and id, and the placeholder a shape is.</summary>
    private void Describe(SlideElement item, XElement element)
    {
        item.Name ??= Cut(Attr(element, Draw + "name"));
        item.Description ??= Cut(element.Element(Svg + "desc")?.Value ?? element.Element(Svg + "title")?.Value);
        item.Link ??= Cut(element.Element(Office + "event-listeners")?.Elements(Presentation + "event-listener")
            .Where(e => Attr(e, Presentation + "action") == "show").Select(e => Attr(e, XLink + "href")).FirstOrDefault());
        if (item is not SlideShape shape)
            return;
        // Only text is a placeholder of the model's kinds: a picture or chart in one is itself.
        if (!shape.IsPicture)
            shape.Placeholder = Kind(Attr(element, Presentation + "class"));
        if ((Attr(element, Draw + "id") ?? Attr(element, Xml + "id")) is { } id)
            _byId.TryAdd(id, shape);
    }

    /// <summary>An empty title, outline or subtitle placeholder of a page, which a deck to edit keeps.</summary>
    private SlideShape? EmptyPlaceholder(XElement element, string placeholder, PageContext context)
    {
        if (Kind(placeholder) is not (PlaceholderKind.Title or PlaceholderKind.Body or PlaceholderKind.Subtitle) || Place(element, context) is not { } place)
            return null;
        _budget.Object();
        var shape = Placed(place);
        shape.Paths = [Rectangle(shape.Bounds)];
        Describe(shape, element);
        return shape;
    }

    /// <summary>The shapes a draw:a goes around, each with its link; one alone without a group.</summary>
    private static SlideElement? Linked(SlideGroup group, string? href)
    {
        foreach (var child in group.Children)
            child.Link ??= Cut(href);
        return group.Children.Count switch { 0 => null, 1 => group.Children[0], _ => Whole(group) };
    }

    /// <summary>Keeps the ids of the shapes a connector joins until the page's shapes are all read.</summary>
    private void Joins(SlideShape connector, XElement element)
    {
        var (start, end) = (Attr(element, Draw + "start-shape"), Attr(element, Draw + "end-shape"));
        if (start is not null || end is not null)
            _joins.Add((connector, start, end));
    }

    private static string? Cut(string? text) =>
        string.IsNullOrWhiteSpace(text) ? null : text.Length > MaxDescription ? text[..MaxDescription] : text;

    // ───────────────────────── Notes ─────────────────────────

    /// <summary>The text of a page's notes, a paragraph (or a line of one) per entry, without empty ones at the end.</summary>
    private List<string> Notes(XElement page, PageContext context)
    {
        var lines = new List<string>();
        foreach (var frame in page.Element(Presentation + "notes")?.Elements(Draw + "frame").Where(f => Attr(f, Presentation + "class") == "notes"
                     && Attr(f, Presentation + "placeholder") != "true") ?? [])
        {
            foreach (var box in frame.Elements(Draw + "text-box"))
            {
                var state = new FrameState { Chain = [], Context = context, Scope = OdfScope.Content };
                var paragraphs = new List<HParagraph>();
                Blocks(box.Elements(), state, paragraphs, 0, null);
                foreach (var paragraph in paragraphs)
                {
                    var line = new System.Text.StringBuilder();
                    foreach (var inline in HDocumentWalker.InlinesOf(paragraph.Inlines))
                    {
                        switch (inline)
                        {
                            case HText text:
                                line.Append(text.Text);
                                break;
                            case HTab:
                                line.Append('\t');
                                break;
                            case HField:
                                line.Append(context.Number.ToString(System.Globalization.CultureInfo.InvariantCulture));
                                break;
                            case HLineBreak:
                                lines.Add(line.ToString());
                                line.Clear();
                                break;
                        }
                    }
                    lines.Add(line.ToString());
                }
            }
        }
        while (lines.Count > 0 && string.IsNullOrWhiteSpace(lines[^1]))
            lines.RemoveAt(lines.Count - 1);
        return lines;
    }

    // ───────────────────────── Pictures ─────────────────────────

    /// <summary>A frame's picture with its crop and colour changes.</summary>
    private static PictureFill PictureOf(byte[] bytes, OdfProps props) =>
        new(new SlideImage(bytes), Crop(props[Fo + "clip"], bytes), SKRect.Empty, null, Recolour(props));

    /// <summary>
    /// What fo:clip "rect(top, right, bottom, left)" cuts off a picture's edges, as fractions of its size (taken at 96
    /// dpi); empty when it cuts nothing or the picture's size can't be read.
    /// </summary>
    private static SKRect Crop(string? clip, byte[] data)
    {
        if (clip?.Contains("rect", StringComparison.Ordinal) != true)
            return SKRect.Empty;
        var edges = clip.Replace("rect", "", StringComparison.Ordinal).Trim('(', ')', ' ').Split([',', ' '], StringSplitOptions.RemoveEmptyEntries)
            .Select(edge => edge == "auto" ? 0 : Math.Max(0, Points(edge) ?? 0)).ToArray();
        if (edges is not [var top, var right, var bottom, var left] || edges.All(edge => edge <= 0.01))
            return SKRect.Empty;
        using var stream = new MemoryStream(data, writable: false);
        if (PictureSize.Read(stream) is not { Width: > 0, Height: > 0 } size)
            return SKRect.Empty;
        var (width, height) = (size.Width * 0.75f, size.Height * 0.75f);
        var crop = new SKRect(left / width, top / height, right / width, bottom / height);
        return crop.Left + crop.Right >= 0.99f || crop.Top + crop.Bottom >= 0.99f ? SKRect.Empty : crop;
    }

    /// <summary>A picture's opacity, colour mode, luminance and contrast; null for none.</summary>
    private static PictureEffects? Recolour(OdfProps props)
    {
        float Percent(string name, float fallback) => (float)(OdfNames.Percent(props[Draw + name]) is { } p ? Math.Clamp(p, -100, 100) / 100 : fallback);
        var mode = props[Draw + "color-mode"];
        var effects = new PictureEffects(Alpha: Math.Max(0, Percent("image-opacity", 1)), Grayscale: mode == "greyscale", BiLevel: mode == "mono" ? 0.5f : null,
            Brightness: Percent("luminance", 0), Contrast: Percent("contrast", 0));
        return effects.IsNone ? null : effects;
    }

    /// <summary>Mirrors a picture as style:mirror says ("vertical", "horizontal", both, or none).</summary>
    private static void Mirror(SlideShape shape, OdfProps props)
    {
        if (props[Style + "mirror"] is not { } mirror)
            return;
        shape.FlipVertical ^= mirror.Contains("vertical", StringComparison.Ordinal);
        shape.FlipHorizontal ^= mirror.Contains("horizontal", StringComparison.Ordinal);
    }
}
