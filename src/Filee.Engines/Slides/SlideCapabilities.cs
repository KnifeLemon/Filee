// What the slide renderer doesn't draw yet, named before a deck is converted (ICapabilityCheck through
// FileeRendererConverter): such a deck takes the route it would take without the renderer (LibreOffice). Only the
// shown slides and the layouts and masters they use are looked at, as the reader reads them.
//
// Named: charts ChartReader doesn't draw (3D plots mixed with flat ones, maps) without a stored picture, SmartArt without
// its stored drawing, OLE objects and other embedded content without a picture, ink without a picture that InkReader
// can't read whole, effect DAGs that say more than a list of effects could (PptxSlideReader.SimpleDag; every
// effect of a list is drawn, on shapes, pictures, groups, tables, backgrounds and text), solids drawn as wire frames,
// text warps not in TextWarps, preset shapes not in PresetShapes, and TIFF and JPEG XR pictures that can't be read.
//
// For a deck written as another one (editable) hidden slides are looked at too, and its note also counts what a picture
// of the slides doesn't show: animations and transitions, videos and sounds (their picture stays) and form controls.
// What the ODP writer loses of effects and 3D it says itself (OdpWriter.LosesEffects).
//
// A PowerPoint 97–2003 deck is looked through as the PPTX package it translates to, after what the translation leaves
// out (Office/Ppt: damaged freeforms, PICT pictures, objects without a picture); a PowerPoint 95 file is named as such.
//
// Each slide, layout and master is looked through once, in one pass over its elements, however often the presentation
// lists it or slides use it; the scan stops when the conversion is cancelled.
//
// The same pass, run to the end (Count), is the deck's note when the renderer draws it anyway (no LibreOffice, or the
// user's choice): each kind it met with its count (SlideLeftOut), and objects and charts drawn from their stored
// pictures, which the check lets through.

using System.Xml.Linq;
using Filee.Engines.Documents;
using Filee.Engines.Office.Ppt;

namespace Filee.Engines.Slides;

internal static class SlideCapabilities
{
    private static readonly XNamespace P = "http://schemas.openxmlformats.org/presentationml/2006/main";
    private static readonly XNamespace A = DrawingColors.A;
    private static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";

    /// <summary>The first thing in the deck the renderer doesn't draw; null when it draws everything (or the file can't be read).</summary>
    /// <param name="editable">For a deck written as another one, its hidden slides too.</param>
    public static string? FirstUnsupported(string path, CancellationToken cancellationToken = default, bool editable = false)
    {
        try
        {
            if (PptReader.Unsupported(path) is { } old)
                return old;
            using var package = SlidePackage.Open(path);
            return package.Dropped ?? Scan(package, null, cancellationToken, editable);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or Core.Conversion.ConversionRefusedException)
        {
            // A damaged or hostile file: the conversion stops with the reader's own message.
            return null;
        }
    }

    /// <summary>
    /// What the renderer leaves out of or draws another way in the deck in <paramref name="package"/>, counted by kind
    /// for the deck's note: what a PowerPoint 97–2003 translation left out, everything the check would name, and
    /// embedded objects and charts drawn from the picture stored for them. The check's pass, to the end.
    /// </summary>
    /// <param name="editable">The deck written as another one, not drawn.</param>
    public static void Count(SlidePackage package, SlideLeftOut leftOut, CancellationToken cancellationToken = default, bool editable = false)
    {
        foreach (var (kind, count) in package.DroppedKinds.Where(k => editable || k.Key != SlideLeftOut.Animations))
            leftOut.Add(kind, count);
        Scan(package, leftOut, cancellationToken, editable);
    }

    /// <summary>The first feature named; with <paramref name="leftOut"/>, every element is looked at and counted.</summary>
    private static string? Scan(SlidePackage package, SlideLeftOut? leftOut, CancellationToken cancellationToken, bool editable)
    {
        var presentationPart = package.MainPart ?? "ppt/presentation.xml";
        var presentation = package.Part(presentationPart);
        if (presentation is null)
            return null;
        // Slides, then their layouts and masters, each once however often it is listed or used.
        var parts = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var listed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var themes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var id in presentation.Element(P + "sldIdLst")?.Elements(P + "sldId") ?? [])
        {
            cancellationToken.ThrowIfCancellationRequested();
            var slide = package.Target(presentationPart, (string?)id.Attribute(R + "id"));
            if (slide is null || !listed.Add(slide) || package.Part(slide) is not { } root || !editable && (string?)root.Attribute("show") is "0" or "false")
                continue;
            if (editable && Moves(root))
                leftOut?.Add(SlideLeftOut.Animations);
            if (seen.Add(slide))
                parts.Add(slide);
            var layout = package.TargetOfType(slide, "/slideLayout");
            var master = layout is null ? null : package.TargetOfType(layout, "/slideMaster");
            foreach (var part in new[] { layout, master })
            {
                if (part is not null && seen.Add(part))
                    parts.Add(part);
            }
            if (master is not null && package.TargetOfType(master, "/theme") is { } theme)
                themes.Add(theme);
        }

        // Effects the theme's styles give shapes that reference them (effectRef idx = 1, 2, 3).
        var themedEffects = new HashSet<int>();
        foreach (var theme in themes)
        {
            var styles = package.Part(theme)?.Descendants(A + "effectStyleLst").FirstOrDefault()?.Elements(A + "effectStyle").ToList() ?? [];
            for (var i = 0; i < styles.Count; i++)
            {
                if (styles[i].Element(A + "effectDag") is { } dag && PptxSlideReader.SimpleDag(dag) is null)
                    themedEffects.Add(i + 1);
            }
        }

        string? first = null;
        foreach (var part in parts)
        {
            if (package.Part(part) is not { } root)
                continue;
            var feature = Part(package, part, root, themedEffects, leftOut, cancellationToken, editable);
            first ??= feature;
            if (first is not null && leftOut is null)
                return first;
        }
        return first;
    }

    /// <summary>Elements of a slide's timing that animate something (PowerPoint also writes an empty timing root).</summary>
    private static readonly HashSet<string> Animating = ["anim", "animClr", "animEffect", "animMotion", "animRot", "animScale", "set"];

    /// <summary>Whether a slide has a transition (or goes on by itself) or animations.</summary>
    private static bool Moves(XElement slide)
    {
        var own = slide.Elements().SelectMany(e => e.Name.LocalName == "AlternateContent" ? e.Elements().Elements() : [e]).ToList();
        return own.Any(e => e.Name.LocalName == "transition" && (e.HasElements || e.Attribute("advTm") is not null))
               || own.Where(e => e.Name.LocalName == "timing").Any(e => e.Descendants().Any(d => d.Name.Namespace == P && Animating.Contains(d.Name.LocalName)));
    }

    /// <summary>
    /// The elements under <paramref name="root"/> in document order, without what a fallback replaces: the choice of an
    /// mc:AlternateContent that has a fallback is not drawn, so it isn't looked at; but an Office 2016 chart's frame in
    /// it is (the slide renderer draws it when ChartReader reads its part).
    /// </summary>
    private static IEnumerable<XElement> Drawn(XElement root)
    {
        var open = new Stack<IEnumerator<XElement>>();
        open.Push(root.Elements().GetEnumerator());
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
            yield return element;
            var below = element.Elements();
            if (element.Name.LocalName == "AlternateContent" && below.Any(e => e.Name.LocalName == "Fallback"))
            {
                // An Office 2016 chart in the choice is looked at: it is drawn from its part, or else from the fallback.
                if (Charts.ChartReader.ChartExChoice(element) is { Choice: var choice })
                {
                    foreach (var data in choice.Descendants().Where(d => d.Name.LocalName == "graphicData").Take(1))
                        yield return data;
                }
                below = PptxSlideReader.InkChoice(element) is { } ink ? [ink] : below.Where(e => e.Name.LocalName != "Choice");
            }
            open.Push(below.GetEnumerator());
        }
    }

    /// <summary>
    /// What an element is to the check (<c>Feature</c>, null when it is drawn as it is) and to the note (<c>Kind</c>,
    /// null when nothing is lost).
    /// </summary>
    private readonly record struct Finding(string? Feature, string? Kind);

    private static string? Part(SlidePackage package, string part, XElement root, HashSet<int> themedEffects, SlideLeftOut? leftOut,
        CancellationToken cancellationToken, bool editable)
    {
        var count = 0;
        string? first = null;
        foreach (var element in Drawn(root))
        {
            if (++count % 4096 == 0)
                cancellationToken.ThrowIfCancellationRequested();
            var finding = element.Name.LocalName switch
            {
                "graphicData" => Graphic(package, part, element),
                "contentPart" => Ink(package, part, element, editable, cancellationToken),
                "effectLst" when element.HasElements && !Effective(element.Parent) => new Finding(null, "effects"),
                "effectDag" when element.HasElements && !Effective(element.Parent) => new Finding(null, "effects"),
                "effectDag" when PptxSlideReader.SimpleDag(element) is null => new Finding("shadows and effects", "effects"),
                "effectLst" or "effectDag" when element.HasElements && IsDeep(element.Parent) => new Finding(null, "effects"),
                "effectRef" when int.TryParse((string?)element.Attribute("idx"), out var index) && themedEffects.Contains(index) =>
                    new Finding("shadows and effects", "effects"),
                "sp3d" when (string?)element.Attribute("prstMaterial") == "legacyWireframe" => new Finding("3D effects", "effects"),
                "prstTxWarp" when (string?)element.Attribute("prst") is { } warp && !TextWarps.Known(warp) => new Finding($"the text warp {warp}", "wordart"),
                "prstGeom" when (string?)element.Attribute("prst") is { } preset && !PresetShapes.Known(preset) =>
                    new Finding($"the preset shape {preset}", "shapes"),
                "blip" => Picture(package, part, element),
                "videoFile" or "quickTimeFile" when editable => new Finding(null, "videos"),
                "audioFile" or "wavAudioFile" or "audioCd" when editable => new Finding(null, "objects"),
                "control" when editable && element.Name.Namespace == P => new Finding(null, "form_controls"),
                _ => default,
            };
            if (finding.Kind is { } kind)
                leftOut?.Add(kind);
            first ??= finding.Feature;
            if (first is not null && leftOut is null)
                return first;
        }
        return first;
    }

    /// <summary>Whether the effects in <paramref name="properties"/> are drawn: a shape's, a group's, a table's, the background's or a run's.</summary>
    private static bool Effective(XElement? properties) => properties?.Name.LocalName switch
    {
        "spPr" or "grpSpPr" or "tblPr" or "bgPr" or "rPr" or "defRPr" or "endParaRPr" => true,
        _ => false,
    };

    /// <summary>Whether <paramref name="properties"/> are those of a group or table in so many groups with effects that its own aren't drawn.</summary>
    private static bool IsDeep(XElement? properties) => properties?.Name.LocalName is "grpSpPr" or "tblPr"
        && properties.Ancestors(P + "grpSp").Skip(properties.Name.LocalName == "tblPr" ? 0 : 1).Count(g => g.Element(P + "grpSpPr")?.Elements().Any(e => e.Name.LocalName is "effectLst" or "effectDag" && e.HasElements) == true)
            >= SlideRenderer.MaxEffectGroups;

    /// <summary>
    /// A graphic frame's content: tables are drawn; charts, SmartArt and objects only with what they store for drawing.
    /// An object, or a chart ChartReader doesn't draw, is drawn from its stored picture when it has one (the note says so).
    /// </summary>
    private static Finding Graphic(SlidePackage package, string part, XElement data)
    {
        var uri = (string?)data.Attribute("uri") ?? "";
        if (data.Element(A + "tbl") is not null)
            return default;
        var pictured = data.Descendants(P + "pic").Any();
        if (uri.EndsWith("/chart", StringComparison.Ordinal))
        {
            var target = package.Target(part, (string?)data.Element(Charts.ChartReader.C + "chart")?.Attribute(R + "id"));
            if (Charts.ChartReader.Read(target is null ? null : package.Part(target), DrawingColors.FromTheme(null)).LeftOut is not { } chart)
                return default;
            return pictured ? new Finding(null, "charts_pictured") : new Finding(chart, "charts");
        }
        if (uri.EndsWith("/chartex", StringComparison.Ordinal))
        {
            // Drawn from its part when ChartReader reads it, else from the picture saved as the fallback.
            var target = package.Target(part, (string?)data.Element(Charts.ChartReader.Cx + "chart")?.Attribute(R + "id"));
            if (Charts.ChartReader.Read(target is null ? null : package.Part(target), DrawingColors.FromTheme(null)).Chart is not null)
                return default;
            pictured |= data.Ancestors().FirstOrDefault(a => a.Name.LocalName == "AlternateContent")?.Elements()
                .Any(e => e.Name.LocalName == "Fallback" && e.Descendants(P + "pic").Any()) == true;
            return pictured ? new Finding(null, "charts_pictured") : new Finding("charts", "charts");
        }
        // SmartArt is drawn from the drawing PowerPoint keeps with it, never from a picture.
        if (uri.EndsWith("/diagram", StringComparison.Ordinal))
            return package.Part(package.DiagramDrawing(part, data)) is not null ? default : new Finding(pictured ? null : "SmartArt", "smartart");
        if (pictured)
            return new Finding(null, "objects_pictured");
        return new Finding(uri.EndsWith("/ole", StringComparison.Ordinal) ? "OLE objects" : "embedded objects", "objects");
    }

    /// <summary>Ink without a picture is drawn from its strokes; written as shapes a highlighter's only let through what is under them.</summary>
    private static Finding Ink(SlidePackage package, string part, XElement content, bool editable, CancellationToken cancellationToken) =>
        package.Ink(part, content, cancellationToken) is not { IsWhole: true } ink ? new Finding("ink", "ink")
        : editable && ink.Strokes.Any(s => s.Brush.IsMarker) ? new Finding(null, "effects") : default;

    private static Finding Picture(SlidePackage package, string part, XElement blip)
    {
        var target = package.Target(part, (string?)blip.Attribute(R + "embed"));
        // Both are read by their header here; one that is damaged or larger than allowed is LibreOffice's to try.
        var kind = target is null ? null : DocumentPackage.SafeExtension(target) switch
        {
            ".tif" or ".tiff" => "TIFF pictures",
            ".wdp" or ".jxr" or ".hdp" => "JPEG XR pictures",
            _ => null,
        };
        return kind is not null && package.Bytes(target) is { } bytes && !SlideImages.CanDraw(bytes, package.Limits) ? new Finding(kind, "pictures") : default;
    }
}
