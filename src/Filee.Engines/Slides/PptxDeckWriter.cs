// Writes a PowerPoint presentation (PresentationML, ECMA-376) from the slide model (SlideModel.cs), so OpenDocument
// presentations become PPTX, PPSX, POTX and their macro-enabled kinds without LibreOffice, as slides to edit. The counterpart of PptxSlideReader:
// a deck written here reads back into the same model. (Documents are laid out on slides by Hwp/Hwpx/Pptx/PptxWriter.)
//
// Split over partial files:
//  * PptxDeckWriter.cs          the package: presentation, masters, layouts, themes, slides, notes;
//  * PptxDeckWriter.Shapes.cs   elements: shapes with preset or custom geometry, lines and connectors, pictures, groups,
//                               tables, charts; placement;
//  * PptxDeckWriter.Styles.cs   fills, lines, effects, 3D, pictures of the package, links;
//  * PptxDeckWriter.Text.cs     text bodies: paragraphs, bullets and numbers, runs, fields, links, equations, and what
//                               of it is inherited.
//
// Masters and layouts. A deck read to be edited says which master each slide is on (Slide.Master): each becomes a slide
// master with a theme of its own, its shapes, and its placeholders, whose text levels are the master's text styles. The
// layouts of a master are the sets of placeholders its slides have (Title Slide, Title and Content, Two Content, Title
// Only, Blank, ...), their boxes the first such slide's. A slide's placeholders then say only what is different from their
// layout and level: a title in its place in the master's look is its text. Slides without a master (a deck read for
// drawing) share a plain one, with all their shapes on the slides. The fonts most text is in are the theme's, links'
// most common colour its link colour.
//
// Slides larger or smaller than PowerPoint allows (1 to 56 inches a side) are scaled to fit, texts and lines with them.
//
// Hostile input: the model comes from bounded readers; the writer adds a cap on the XML it makes, on group nesting and
// on the bytes of pictures, each refused through DocumentLimits, and stops when cancelled. Links go through the
// document writer's check (web and mail addresses only); no path of the source is written.

using System.Globalization;
using System.Text;
using Filee.Engines.Documents;
using Filee.Engines.Hwp.Hwpx;
using Filee.Engines.Hwp.Hwpx.Pptx;
using Filee.Engines.Odf;
using Filee.Engines.Office;
using SkiaSharp;
using static Filee.Engines.Hwp.Hwpx.Pptx.PresentationPackage;

namespace Filee.Engines.Slides;

/// <summary>Converts a <see cref="SlideDeck"/> into a PowerPoint package.</summary>
internal sealed partial class PptxDeckWriter : IDisposable
{
    /// <summary>
    /// What the writer writes: a presentation, a slide show, a template, and the macro-enabled kind of each (without
    /// macros), all the same package by another type.
    /// </summary>
    public static readonly string[] Targets = ["pptx", "ppsx", "potx", "pptm", "ppsm", "potm"];

    /// <summary>Characters of XML written for one deck at most.</summary>
    internal const long MaxXmlCharacters = 512L * 1024 * 1024;

    /// <summary>Body placeholders a layout has at most; a slide's others are text boxes.</summary>
    private const int MaxBodies = 8;

    private readonly SlideDeck _deck;
    private readonly DocumentLimits _limits;
    private readonly CancellationToken _token;
    private readonly PresentationPackage _package;

    /// <summary>What lengths and sizes are multiplied by, for a deck of a size PowerPoint doesn't take.</summary>
    private readonly double _scale;

    private long _characters;

    private PptxDeckWriter(SlideDeck deck, PresentationPackage package, DocumentLimits limits, CancellationToken token)
    {
        _deck = deck;
        _package = package;
        _limits = limits;
        _token = token;
        var (longest, shortest) = (Math.Max(deck.Width, deck.Height) * EmuPerPoint, Math.Min(deck.Width, deck.Height) * EmuPerPoint);
        _scale = longest > MaxSlideSide ? MaxSlideSide / longest : shortest is > 0 and < MinSlideSide ? Math.Min(MinSlideSide / shortest, MaxSlideSide / longest) : 1;
        _fonts = ThemeFonts.Of(deck);
        _linkColor = CommonLinkColor(deck);
    }

    public void Dispose() => DisposeDrawing();

    /// <summary>Writes <paramref name="deck"/> as a file of <paramref name="format"/> (<see cref="Targets"/>), replaced atomically.</summary>
    public static void Write(SlideDeck deck, string outputPath, string format = "pptx", DocumentLimits? limits = null, CancellationToken cancellationToken = default)
    {
        using var package = new PresentationPackage(outputPath);
        using var writer = new PptxDeckWriter(deck, package, limits ?? DocumentLimits.Default, cancellationToken);
        writer.WritePackage(OoxmlConverter.Variants[format].ContentType);
        package.Save();
    }

    // ───────────────────────── Parts ─────────────────────────

    /// <summary>A part with shapes being written: its relationships and shape ids.</summary>
    private sealed class Part
    {
        public List<(string Id, string Type, string Target, bool External)> Relationships { get; } = [];

        private readonly Dictionary<(string Type, string Target, bool External), string> _known = [];
        private readonly Dictionary<SlideElement, int> _ids = new(ReferenceEqualityComparer.Instance);
        private int _lastId = 1;

        /// <summary>A slide, whose links may lead to other slides.</summary>
        public bool IsSlide { get; init; }

        public string Relate(string type, string target, bool external = false)
        {
            if (_known.TryGetValue((type, target, external), out var known))
                return known;
            var id = "rId" + N(Relationships.Count + 1);
            Relationships.Add((id, type, target, external));
            return _known[(type, target, external)] = id;
        }

        public int NextId() => ++_lastId;

        /// <summary>The id of an element, the same however often it is asked for (a connector names the shapes it joins).</summary>
        public int Id(SlideElement element) => _ids.TryGetValue(element, out var id) ? id : _ids[element] = NextId();
    }

    private Part _part = new();

    private void Write(string name, string xml, string contentType)
    {
        _characters += xml.Length;
        if (_characters > MaxXmlCharacters)
            throw DocumentLimits.TooLarge($"The presentation would need more than {DocumentLimits.Count(MaxXmlCharacters)} characters of XML.");
        _package.Write(name, xml, contentType);
    }

    /// <summary>A slide master being written: the model's, its number, look of its text and layouts.</summary>
    private sealed class MasterPart(SlideMaster source, int number)
    {
        public SlideMaster Source { get; } = source;
        public int Number { get; } = number;

        /// <summary>The notes master's theme is theme2, so the second slide master's is theme3.</summary>
        public string Theme => $"theme{N(Number == 1 ? 1 : Number + 1)}.xml";

        /// <summary>The placeholders the master has in the file: the model's, and a title and body where it has none.</summary>
        public List<SlidePlaceholder> Placeholders { get; } = [];

        public List<LayoutPart> Layouts { get; } = [];
    }

    /// <summary>A slide layout: the placeholders its slides have, each with its box.</summary>
    private sealed class LayoutPart(MasterPart master, int number, List<Slot> slots)
    {
        public MasterPart Master { get; } = master;
        public int Number { get; } = number;
        public List<Slot> Slots { get; } = slots;
    }

    /// <summary>A placeholder of a layout: its kind, its place among those of its kind (0 = the first), its box.</summary>
    private sealed record Slot(PlaceholderKind Kind, int Index, SKRect Bounds)
    {
        /// <summary>The p:ph of the placeholder on a slide or layout.</summary>
        public string Tag(bool titleSlide) => Kind switch
        {
            PlaceholderKind.Title => titleSlide ? "<p:ph type=\"ctrTitle\"/>" : "<p:ph type=\"title\"/>",
            PlaceholderKind.Subtitle => titleSlide ? "<p:ph type=\"subTitle\" idx=\"1\"/>" : "<p:ph type=\"subTitle\" idx=\"9\"/>",
            PlaceholderKind.Body => $"<p:ph idx=\"{N(Index == 0 ? 1 : 12 + Index)}\"/>",
            PlaceholderKind.DateTime => "<p:ph type=\"dt\" sz=\"half\" idx=\"10\"/>",
            PlaceholderKind.Footer => "<p:ph type=\"ftr\" sz=\"quarter\" idx=\"11\"/>",
            _ => "<p:ph type=\"sldNum\" sz=\"quarter\" idx=\"12\"/>",
        };
    }

    /// <summary>The shapes of the slide being written that are placeholders, with their slots.</summary>
    private readonly Dictionary<SlideShape, Slot> _slots = new(ReferenceEqualityComparer.Instance);

    private MasterPart _master = null!;
    private LayoutPart? _layout;

    /// <summary>A slide's title and subtitle placeholders, as the Title Slide layout has them.</summary>
    private static bool IsTitleSlide(LayoutPart layout) => layout.Slots.Any(s => s.Kind == PlaceholderKind.Subtitle) && layout.Slots.All(s => s.Kind != PlaceholderKind.Body);

    /// <summary>The indices of the deck's slides by name, for links to them.</summary>
    private readonly Dictionary<string, int> _slideNames = new(StringComparer.Ordinal);

    private void WritePackage(string presentationType)
    {
        for (var i = 0; i < _deck.Slides.Count; i++)
        {
            if (_deck.Slides[i].Name is { } name)
                _slideNames.TryAdd(name, i);
        }

        var plain = new SlideMaster();
        var masters = new Dictionary<SlideMaster, MasterPart>(ReferenceEqualityComparer.Instance);
        MasterPart MasterOf(SlideMaster source)
        {
            if (masters.TryGetValue(source, out var known))
                return known;
            var part = new MasterPart(source, masters.Count + 1);
            part.Placeholders.AddRange(source.Placeholders.Where(p => p.Kind == PlaceholderKind.Subtitle || Box(p.Bounds) is not null));
            foreach (var kind in new[] { PlaceholderKind.Body, PlaceholderKind.Title })
            {
                if (part.Placeholders.All(p => p.Kind != kind))
                    part.Placeholders.Insert(0, Default(kind, source.Placeholder(kind)));
            }
            return masters[source] = part;
        }

        // Which layout each slide is on; the layouts are made as slides need them.
        var layouts = 0;
        var ofSlide = new LayoutPart[_deck.Slides.Count];
        for (var i = 0; i < _deck.Slides.Count; i++)
        {
            var master = MasterOf(_deck.Slides[i].Master ?? plain);
            var slots = Slots(_deck.Slides[i], master).Where(s => s.Slot.Kind is PlaceholderKind.Title or PlaceholderKind.Subtitle or PlaceholderKind.Body).Select(s => s.Slot).ToList();
            var layout = master.Layouts.FirstOrDefault(l => l.Slots.Select(s => (s.Kind, s.Index)).SequenceEqual(slots.Select(s => (s.Kind, s.Index))));
            if (layout is null)
                master.Layouts.Add(layout = new LayoutPart(master, ++layouts, slots));
            ofSlide[i] = layout;
        }
        // A presentation has a master, and a master a layout.
        if (masters.Count == 0)
            MasterOf(plain);
        foreach (var master in masters.Values.Where(m => m.Layouts.Count == 0))
            master.Layouts.Add(new LayoutPart(master, ++layouts, []));

        var notes = 0;
        for (var i = 0; i < _deck.Slides.Count; i++)
        {
            _token.ThrowIfCancellationRequested();
            var hasNotes = _deck.Slides[i].Notes.Count > 0;
            WriteSlide(_deck.Slides[i], i + 1, ofSlide[i], hasNotes);
            if (!hasNotes)
                continue;
            _package.WriteNotesSlide(i + 1, _deck.Slides[i].Notes);
            _characters += _deck.Slides[i].Notes.Sum(l => (long)l.Length);
            notes++;
        }
        foreach (var master in masters.Values)
            WriteMaster(master);
        WritePresentation(presentationType, [.. masters.Values], notes);
        if (notes > 0)
            _package.WriteNotesMaster(SlideSide(_deck.Width), SlideSide(_deck.Height));
        _package.WriteCommonParts(_deck.Title, [], _deck.Slides.Count, notes, _tables ? PlainTableStyle : "");
    }

    /// <summary>A side of the slide in EMU, within what PowerPoint takes.</summary>
    private long SlideSide(float points) => Math.Clamp((long)Math.Round(points * _scale * EmuPerPoint), MinSlideSide, MaxSlideSide);

    private void WritePresentation(string type, List<MasterPart> masters, int notes)
    {
        var relationships = new Part();
        relationships.Relate("slideMaster", "slideMasters/slideMaster1.xml");
        relationships.Relate("theme", "theme/theme1.xml");
        relationships.Relate("presProps", "presProps.xml");
        relationships.Relate("viewProps", "viewProps.xml");
        relationships.Relate("tableStyles", "tableStyles.xml");
        var sb = new StringBuilder($"<p:presentation {Namespaces} saveSubsetFonts=\"1\"><p:sldMasterIdLst>");
        foreach (var master in masters)
            sb.Append($"<p:sldMasterId id=\"{MasterId(master)}\" r:id=\"{relationships.Relate("slideMaster", $"slideMasters/slideMaster{N(master.Number)}.xml")}\"/>");
        sb.Append("</p:sldMasterIdLst>");
        if (notes > 0)
            sb.Append($"<p:notesMasterIdLst><p:notesMasterId r:id=\"{relationships.Relate("notesMaster", "notesMasters/notesMaster1.xml")}\"/></p:notesMasterIdLst>");
        if (_deck.Slides.Count > 0)
        {
            sb.Append("<p:sldIdLst>");
            for (var i = 0; i < _deck.Slides.Count; i++)
                sb.Append($"<p:sldId id=\"{N(256 + i)}\" r:id=\"{relationships.Relate("slide", $"slides/slide{N(i + 1)}.xml")}\"/>");
            sb.Append("</p:sldIdLst>");
        }
        sb.Append($"<p:sldSz cx=\"{N(SlideSide(_deck.Width))}\" cy=\"{N(SlideSide(_deck.Height))}\"/><p:notesSz cx=\"{N(NotesWidth)}\" cy=\"{N(NotesHeight)}\"/><p:defaultTextStyle>");
        for (var level = 1; level <= Levels; level++)
            sb.Append(LevelXml(level, _plainText));
        sb.Append("</p:defaultTextStyle></p:presentation>");
        Write("ppt/presentation.xml", sb.ToString(), type);
        _package.Write("ppt/_rels/presentation.xml.rels", Rels(relationships.Relationships));
    }

    /// <summary>Masters' ids; PowerPoint takes ids from 2^31 on for masters and layouts, no two alike.</summary>
    private static string MasterId(MasterPart master) => N(2147483648L + master.Number - 1);

    // ───────────────────────── Masters and layouts ─────────────────────────

    private void WriteMaster(MasterPart master)
    {
        _token.ThrowIfCancellationRequested();
        _part = new Part();
        (_master, _layout) = (master, null);
        _slots.Clear();
        var layouts = new StringBuilder("<p:sldLayoutIdLst>");
        foreach (var layout in master.Layouts)
            layouts.Append($"<p:sldLayoutId id=\"{LayoutId(layout)}\" r:id=\"{_part.Relate("slideLayout", $"../slideLayouts/slideLayout{N(layout.Number)}.xml")}\"/>");
        layouts.Append("</p:sldLayoutIdLst>");
        _part.Relate("theme", "../theme/" + master.Theme);

        var shapes = new StringBuilder();
        foreach (var element in master.Source.Elements)
            Element(shapes, element, SKMatrix.Identity, 0);
        foreach (var placeholder in master.Placeholders.Where(p => p.Kind != PlaceholderKind.Subtitle).OrderBy(p => p.Kind))
            shapes.Append(MasterPlaceholder(placeholder));

        string Style(PlaceholderKind kind)
        {
            var levels = new StringBuilder();
            for (var level = 1; level <= (kind == PlaceholderKind.Title ? 1 : Levels); level++)
                levels.Append(LevelXml(level, LookOf(kind, level - 1)));
            return levels.ToString();
        }
        var other = string.Concat(Enumerable.Range(1, Levels).Select(level => LevelXml(level, _plainText)));
        var name = $"ppt/slideMasters/slideMaster{N(master.Number)}.xml";
        Write(name,
            $"<p:sldMaster {Namespaces} preserve=\"1\"><p:cSld>{Background(master.Source.Background)}{TreeStart}{shapes}</p:spTree></p:cSld>{ColorMap}{layouts}" +
            $"<p:txStyles><p:titleStyle>{Style(PlaceholderKind.Title)}</p:titleStyle><p:bodyStyle>{Style(PlaceholderKind.Body)}</p:bodyStyle><p:otherStyle>{other}</p:otherStyle></p:txStyles></p:sldMaster>",
            PresentationTypes + "slideMaster+xml");
        WriteRels(name);
        _package.Write("ppt/theme/" + master.Theme, Theme(_fonts.Major, _fonts.Minor, _fonts.EastAsian, _linkColor), ThemeType);

        foreach (var layout in master.Layouts)
            WriteLayout(layout);
    }

    /// <summary>Layouts' ids, after any master's.</summary>
    private static string LayoutId(LayoutPart layout) => N(2147483648L + 1_000_000 + layout.Number);

    /// <summary>A master's placeholder: its box, frame settings and, where the text styles don't have it, the look of its text.</summary>
    private string MasterPlaceholder(SlidePlaceholder placeholder)
    {
        var id = _part.NextId();
        var (name, tag, sample) = placeholder.Kind switch
        {
            PlaceholderKind.Title => ("Title Placeholder", "<p:ph type=\"title\"/>", "Click to edit Master title style"),
            PlaceholderKind.Body => ("Text Placeholder", "<p:ph type=\"body\" idx=\"1\"/>", "Click to edit Master text styles"),
            PlaceholderKind.DateTime => ("Date Placeholder", "<p:ph type=\"dt\" sz=\"half\" idx=\"2\"/>", ""),
            PlaceholderKind.Footer => ("Footer Placeholder", "<p:ph type=\"ftr\" sz=\"quarter\" idx=\"3\"/>", ""),
            _ => ("Slide Number Placeholder", "<p:ph type=\"sldNum\" sz=\"quarter\" idx=\"4\"/>", null),
        };
        var fit = placeholder.Kind is PlaceholderKind.Title or PlaceholderKind.Body ? "<a:normAutofit/>" : "";
        var levels = placeholder.Kind is PlaceholderKind.Title or PlaceholderKind.Body ? "" : LevelXml(1, LookOf(placeholder.Kind, 0));
        var text = sample is null
            ? $"<a:p><a:fld id=\"{SlideNumberField}\" type=\"slidenum\"><a:rPr lang=\"en-US\"/><a:t>‹#›</a:t></a:fld></a:p>"
            : sample.Length > 0 ? $"<a:p><a:r><a:rPr lang=\"en-US\"/><a:t>{sample}</a:t></a:r></a:p>" : "<a:p/>";
        return $"<p:sp><p:nvSpPr><p:cNvPr id=\"{N(id)}\" name=\"{name} {N(id - 1)}\"/><p:cNvSpPr><a:spLocks noGrp=\"1\"/></p:cNvSpPr><p:nvPr>{tag}</p:nvPr></p:nvSpPr>" +
               $"<p:spPr>{Xfrm(placeholder.Bounds!.Value)}<a:prstGeom prst=\"rect\"><a:avLst/></a:prstGeom></p:spPr>" +
               $"<p:txBody>{BodyProperties(placeholder.Frame, null, fit)}<a:lstStyle>{levels}</a:lstStyle>{text}</p:txBody></p:sp>";
    }

    private void WriteLayout(LayoutPart layout)
    {
        _part = new Part();
        _layout = layout;
        _part.Relate("slideMaster", $"../slideMasters/slideMaster{N(layout.Master.Number)}.xml");
        var titleSlide = IsTitleSlide(layout);
        var bodies = layout.Slots.Count(s => s.Kind == PlaceholderKind.Body);
        var title = layout.Slots.Any(s => s.Kind == PlaceholderKind.Title);
        var (name, type) = (title, titleSlide, bodies) switch
        {
            (true, true, _) => ("Title Slide", "title"),
            (true, _, 1) when layout.Slots.Count == 2 => ("Title and Content", "obj"),
            (true, _, 2) when layout.Slots.Count == 3 => ("Two Content", "twoObj"),
            (true, false, 0) => ("Title Only", "titleOnly"),
            (false, false, 0) => ("Blank", "blank"),
            _ => ($"Layout {N(layout.Number)}", null),
        };
        var shapes = new StringBuilder();
        foreach (var slot in layout.Slots)
        {
            var id = _part.NextId();
            var master = layout.Master.Placeholders.First(p => p.Kind == slot.Kind || slot.Kind == PlaceholderKind.Subtitle && p.Kind == PlaceholderKind.Body);
            var own = slot is { Index: 0 } && slot.Kind != PlaceholderKind.Subtitle && Near(slot.Bounds, master.Bounds) ? "" : Xfrm(slot.Bounds);
            var subtitle = slot.Kind == PlaceholderKind.Subtitle;
            var frame = subtitle ? BodyProperties(SubtitleOf(layout.Master).Frame, null, "<a:normAutofit/>") : "<a:bodyPr/>";
            var levels = subtitle ? string.Concat(Enumerable.Range(1, Levels).Select(level => LevelXml(level, LookOf(PlaceholderKind.Subtitle, level - 1)))) : "";
            var sample = slot.Kind == PlaceholderKind.Title ? "Click to edit Master title style" : subtitle ? "Click to edit Master subtitle style" : "Click to edit Master text styles";
            shapes.Append($"<p:sp><p:nvSpPr><p:cNvPr id=\"{N(id)}\" name=\"{(slot.Kind == PlaceholderKind.Title ? "Title" : subtitle ? "Subtitle" : "Content Placeholder")} {N(id - 1)}\"/>" +
                          $"<p:cNvSpPr><a:spLocks noGrp=\"1\"/></p:cNvSpPr><p:nvPr>{slot.Tag(titleSlide)}</p:nvPr></p:nvSpPr><p:spPr>{own}</p:spPr>" +
                          $"<p:txBody>{frame}<a:lstStyle>{levels}</a:lstStyle><a:p><a:r><a:rPr lang=\"en-US\"/><a:t>{sample}</a:t></a:r></a:p></p:txBody></p:sp>");
        }
        // The footer, date and number placeholders the master has, for slides made from the layout later.
        foreach (var kind in new[] { PlaceholderKind.DateTime, PlaceholderKind.Footer, PlaceholderKind.SlideNumber })
        {
            if (layout.Master.Placeholders.All(p => p.Kind != kind))
                continue;
            var id = _part.NextId();
            var text = kind == PlaceholderKind.SlideNumber ? $"<a:p><a:fld id=\"{SlideNumberField}\" type=\"slidenum\"><a:rPr lang=\"en-US\"/><a:t>‹#›</a:t></a:fld></a:p>" : "<a:p/>";
            shapes.Append($"<p:sp><p:nvSpPr><p:cNvPr id=\"{N(id)}\" name=\"{PlaceholderName(kind)} {N(id - 1)}\"/><p:cNvSpPr><a:spLocks noGrp=\"1\"/></p:cNvSpPr>" +
                          $"<p:nvPr>{new Slot(kind, 0, default).Tag(false)}</p:nvPr></p:nvSpPr><p:spPr/><p:txBody><a:bodyPr/><a:lstStyle/>{text}</p:txBody></p:sp>");
        }
        var file = $"ppt/slideLayouts/slideLayout{N(layout.Number)}.xml";
        Write(file, $"<p:sldLayout {Namespaces}{(type is null ? "" : $" type=\"{type}\"")} preserve=\"1\"><p:cSld name=\"{name}\">{TreeStart}{shapes}</p:spTree></p:cSld>" +
                    "<p:clrMapOvr><a:masterClrMapping/></p:clrMapOvr></p:sldLayout>", PresentationTypes + "slideLayout+xml");
        WriteRels(file);
    }

    private static string PlaceholderName(PlaceholderKind kind) => kind switch
    {
        PlaceholderKind.Title => "Title",
        PlaceholderKind.Subtitle => "Subtitle",
        PlaceholderKind.Body => "Content Placeholder",
        PlaceholderKind.DateTime => "Date Placeholder",
        PlaceholderKind.Footer => "Footer Placeholder",
        _ => "Slide Number Placeholder",
    };

    /// <summary>A placeholder every master has to have, where PowerPoint puts it, in the look the source gives it if any.</summary>
    private SlidePlaceholder Default(PlaceholderKind kind, SlidePlaceholder? styled)
    {
        var (w, h) = (_deck.Width, _deck.Height);
        var box = kind == PlaceholderKind.Title ? SKRect.Create(0.05f * w, 0.04f * h, 0.9f * w, 0.17f * h) : SKRect.Create(0.05f * w, 0.24f * h, 0.9f * w, 0.62f * h);
        if (styled is not null)
            return styled with { Bounds = box };
        var levels = new List<SlideTextLevel>();
        int[] sizes = kind == PlaceholderKind.Title ? [4400] : [2800, 2400, 2000, 1800, 1800, 1800, 1800, 1800, 1800];
        for (var level = 0; level < sizes.Length; level++)
        {
            var format = new HCharFormat(Size: sizes[level], Color: "#000000");
            var paragraph = new HParagraph { Format = kind == PlaceholderKind.Title ? default : new HParaFormat(Left: 1800 + 3600 * level, FirstLine: -1800, Before: level == 0 ? 1000 : 500), MarkFormat = format };
            if (kind == PlaceholderKind.Body)
                paragraph.Inlines.AddRange([new HText("•", format), new HTab(format)]);
            levels.Add(new SlideTextLevel(paragraph));
        }
        return new SlidePlaceholder(kind, box, new SlideTextFrame { Anchor = kind == PlaceholderKind.Title ? TextAnchor.Middle : TextAnchor.Top }, levels);
    }

    /// <summary>How a subtitle looks: as the master says, else centred text of the body's size without bullets.</summary>
    private static SlidePlaceholder SubtitleOf(MasterPart master)
    {
        if (master.Placeholders.FirstOrDefault(p => p.Kind == PlaceholderKind.Subtitle) is { } own)
            return own;
        var body = master.Placeholders.First(p => p.Kind == PlaceholderKind.Body).Levels[0].Paragraph;
        var paragraph = new HParagraph { Format = new HParaFormat(Align: HAlign.Center), MarkFormat = body.MarkFormat };
        return new SlidePlaceholder(PlaceholderKind.Subtitle, null, new SlideTextFrame(), [new SlideTextLevel(paragraph)]);
    }

    // ───────────────────────── Slides ─────────────────────────

    /// <summary>
    /// The placeholders among a slide's shapes, in order: one title, one subtitle, bodies, and one date, footer and
    /// number each where the master has them. A shape with a look PowerPoint's placeholders can't take is left a shape.
    /// </summary>
    private static List<(SlideShape Shape, Slot Slot)> Slots(Slide slide, MasterPart master)
    {
        var result = new List<(SlideShape, Slot)>();
        var counts = new Dictionary<PlaceholderKind, int>();
        foreach (var shape in slide.Elements.OfType<SlideShape>())
        {
            if (shape.Placeholder is not { } kind || shape.IsPicture || Box(shape.Bounds) is null)
                continue;
            var index = counts.GetValueOrDefault(kind);
            if (index >= (kind == PlaceholderKind.Body ? MaxBodies : 1))
                continue;
            if (kind is PlaceholderKind.DateTime or PlaceholderKind.Footer or PlaceholderKind.SlideNumber && master.Placeholders.All(p => p.Kind != kind))
                continue;
            counts[kind] = index + 1;
            result.Add((shape, new Slot(kind, index, shape.Bounds)));
        }
        // A layout lists the title first, then the others by kind.
        return [.. result.OrderBy(s => s.Item2.Kind).ThenBy(s => s.Item2.Index)];
    }

    /// <summary>A box with finite numbers and a size; null for any other.</summary>
    private static SKRect? Box(SKRect? bounds) =>
        bounds is { } b && float.IsFinite(b.Left) && float.IsFinite(b.Top) && float.IsFinite(b.Right) && float.IsFinite(b.Bottom) && b.Width >= 0 && b.Height >= 0 ? b : null;

    private void WriteSlide(Slide slide, int number, LayoutPart layout, bool hasNotes)
    {
        _part = new Part { IsSlide = true };
        (_master, _layout) = (layout.Master, layout);
        _slots.Clear();
        foreach (var (shape, slot) in Slots(slide, layout.Master))
            _slots[shape] = slot;
        _part.Relate("slideLayout", $"../slideLayouts/slideLayout{N(layout.Number)}.xml");

        var shapes = new StringBuilder();
        foreach (var element in slide.Elements)
            Element(shapes, element, SKMatrix.Identity, 0);
        if (hasNotes)
            _part.Relate("notesSlide", $"../notesSlides/notesSlide{N(number)}.xml");
        // The master's own background shows through unless the slide has another.
        var background = ReferenceEquals(slide.Background, layout.Master.Source.Background) && slide.BackgroundEffects is null ? "" : Background(slide.Background, slide.BackgroundEffects);
        var name = slide.Name is { } own && !IsPageName(own) ? $" name=\"{OdfXml.Escape(own)}\"" : "";
        var file = $"ppt/slides/slide{N(number)}.xml";
        Write(file,
            $"<p:sld {Namespaces}{(slide.ShowsMaster ? "" : " showMasterSp=\"0\"")}{(slide.Hidden ? " show=\"0\"" : "")}><p:cSld{name}>{background}{TreeStart}{shapes}</p:spTree></p:cSld>" +
            "<p:clrMapOvr><a:masterClrMapping/></p:clrMapOvr></p:sld>", PresentationTypes + "slide+xml");
        WriteRels(file);
    }

    /// <summary>The name Impress gives a page nobody named ("page3").</summary>
    private static bool IsPageName(string name) => name.StartsWith("page", StringComparison.Ordinal) && name.Length > 4 && name.AsSpan(4).IndexOfAnyExceptInRange('0', '9') < 0;

    /// <summary>The relationships of the part just written.</summary>
    private void WriteRels(string part)
    {
        var slash = part.LastIndexOf('/');
        _package.Write($"{part[..slash]}/_rels{part[slash..]}.rels", Rels(_part.Relationships));
    }

    /// <summary>A background (p:bg) of <paramref name="fill"/>; white without one.</summary>
    private string Background(SlideFill? fill, SlideEffects? effects = null)
    {
        var xml = fill is null ? "" : Fill(fill);
        return $"<p:bg><p:bgPr>{(xml.Length == 0 ? "<a:solidFill><a:schemeClr val=\"bg1\"/></a:solidFill>" : xml)}{(effects is { IsNone: false } ? Effects(effects) : "<a:effectLst/>")}</p:bgPr></p:bg>";
    }

    // ───────────────────────── Numbers ─────────────────────────

    /// <summary>A length in points in EMU, cut at what PowerPoint's 32-bit coordinates hold.</summary>
    private long Emu(double points) => Emus(points, _scale);

    private static long Emus(double points, double scale) =>
        double.IsFinite(points) ? (long)Math.Round(Math.Clamp(points * scale * EmuPerPoint, -2_000_000_000, 2_000_000_000)) : 0;

    /// <summary>A length in HWPUNIT (1/100 pt) in EMU.</summary>
    private long EmuOf(int hwp) => Emu(hwp / 100.0);

    private static string N(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static string N(long value) => value.ToString(CultureInfo.InvariantCulture);

    /// <summary>A fraction in DrawingML's 100 000ths.</summary>
    internal static string Share(double fraction, double min = 0, double max = 1) =>
        N((long)Math.Round(Math.Clamp(double.IsFinite(fraction) ? fraction : 0, min, max) * 100_000));

    /// <summary>Degrees in DrawingML's 60 000ths, less than a full turn.</summary>
    internal static long Angle(double degrees) =>
        double.IsFinite(degrees) ? (long)Math.Round((degrees % 360 + 360) % 360 * 60_000) % 21_600_000 : 0;
}
