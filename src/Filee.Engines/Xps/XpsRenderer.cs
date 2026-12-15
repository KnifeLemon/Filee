// XPS and OpenXPS (ECMA-388) → PDF, drawn with SkiaSharp (#613): the package's FixedDocumentSequence lists the
// documents, each FixedDocument its pages, and each FixedPage is a tree of Canvas, Path and Glyphs elements drawn in
// order. Brushes, geometry and glyphs live in the partial files next to this one. What can't be drawn yet (visual
// brushes, opacity masks, JPEG XR pictures) is drawn as the outline of its shape and reported once as a notice, never
// dropped without a word.

using System.Globalization;
using System.Xml.Linq;
using SkiaSharp;

namespace Filee.Engines.Xps;

/// <summary>Draws the pages of an XPS document.</summary>
internal sealed partial class XpsRenderer : IDisposable
{
    /// <summary>More pages than this are refused.</summary>
    private const int MaxPages = 10_000;

    /// <summary>Deepest Canvas nesting followed.</summary>
    private const int MaxDepth = 64;

    /// <summary>XPS units (1/96 inch) to PDF points.</summary>
    private const float PointsPerUnit = 72f / 96f;

    /// <summary>A page to draw: its part and its size in XPS units.</summary>
    internal sealed record Page(string Part, double Width, double Height);

    private readonly XpsPackage _package;
    private readonly Dictionary<string, SKTypeface?> _typefaces = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Picture?> _pictures = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, XElement?> _dictionaries = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>What was drawn as an outline or left out, by kind (for the log and the notice).</summary>
    public SortedSet<string> LeftOut { get; } = new(StringComparer.Ordinal);

    public XpsRenderer(string path)
    {
        _package = new XpsPackage(path);
        Pages = FindPages();
    }

    public IReadOnlyList<Page> Pages { get; }

    public void Dispose()
    {
        foreach (var typeface in _typefaces.Values)
            typeface?.Dispose();
        foreach (var picture in _pictures.Values)
            picture?.Image.Dispose();
        _package.Dispose();
    }

    /// <summary>Writes every page as a PDF page of the same size.</summary>
    public void WritePdf(Stream output, string title, bool pdfA, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        var metadata = SKDocumentPdfMetadata.Default;
        metadata.Title = title;
        metadata.Creator = "Filee";
        metadata.Producer = "Filee (Skia PDF)";
        metadata.Creation = DateTime.Now;
        metadata.Modified = DateTime.Now;
        metadata.PdfA = pdfA;
        using var document = SKDocument.CreatePdf(output, metadata);
        for (var i = 0; i < Pages.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var page = Pages[i];
            var root = _package.LoadXml(page.Part)?.Root;
            // The page's own size wins over the one its document gave it; US Letter when neither says.
            var width = Number(root?.Attribute("Width"), page.Width is > 0 ? page.Width : 816);
            var height = Number(root?.Attribute("Height"), page.Height is > 0 ? page.Height : 1056);
            if (width <= 0 || height <= 0 || width > 200_000 || height > 200_000)
                (width, height) = (816, 1056);
            var canvas = document.BeginPage((float)(width * PointsPerUnit), (float)(height * PointsPerUnit));
            canvas.Scale(PointsPerUnit);
            if (root is not null)
                DrawChildren(canvas, root, WithResources(root, new Scope(XpsPackage.DirName(page.Part), [], 0)), cancellationToken);
            document.EndPage();
            progress?.Report((i + 1.0) / Pages.Count);
        }
        document.Close();
    }

    // ───────────────────────── Package structure ─────────────────────────

    /// <summary>The pages of every document of the sequence, in order.</summary>
    private List<Page> FindPages()
    {
        var root = FindSequence() ?? throw new InvalidDataException("The file is not an XPS document: it has no FixedDocumentSequence.");
        var sequence = _package.LoadXml(root)!.Root!;
        // Some writers point the package straight at one FixedDocument.
        var documents = sequence.Name.LocalName == "FixedDocument"
            ? [root]
            : sequence.Elements().Where(e => e.Name.LocalName == "DocumentReference")
                .Select(e => XpsPackage.Resolve(XpsPackage.DirName(root), (string?)e.Attribute("Source")))
                .OfType<string>().Where(_package.Has).ToList();
        var pages = new List<Page>();
        foreach (var name in documents)
        {
            var document = _package.LoadXml(name)!.Root!;
            foreach (var content in document.Elements().Where(e => e.Name.LocalName == "PageContent"))
            {
                if (XpsPackage.Resolve(XpsPackage.DirName(name), (string?)content.Attribute("Source")) is not { } part || !_package.Has(part))
                    continue;
                if (pages.Count == MaxPages)
                    throw new InvalidDataException($"The XPS document has more than {MaxPages:N0} pages; Filee does not read it.");
                pages.Add(new Page(part, Number(content.Attribute("Width"), 0), Number(content.Attribute("Height"), 0)));
            }
        }
        if (pages.Count == 0)
            throw new InvalidDataException("The XPS document has no pages.");
        return pages;
    }

    /// <summary>The FixedDocumentSequence the package's relationships name, or the first one in it.</summary>
    private string? FindSequence()
    {
        if (_package.LoadXml("_rels/.rels")?.Root is { } rels)
        {
            foreach (var relationship in rels.Elements().Where(e => e.Name.LocalName == "Relationship"))
            {
                if (((string?)relationship.Attribute("Type"))?.EndsWith("/fixedrepresentation", StringComparison.OrdinalIgnoreCase) == true
                    && XpsPackage.Resolve("", (string?)relationship.Attribute("Target")) is { } target && _package.Has(target))
                    return target;
            }
        }
        return _package.Names.Where(n => n.EndsWith(".fdseq", StringComparison.OrdinalIgnoreCase)).Order(StringComparer.OrdinalIgnoreCase).FirstOrDefault();
    }

    // ───────────────────────── Drawing ─────────────────────────

    /// <summary>What an element is drawn in: its part's folder (for references) and the resource dictionaries in scope.</summary>
    private sealed record Scope(string BaseDir, IReadOnlyList<Dictionary<string, XElement>> Resources, int Depth)
    {
        public XElement? Find(string key)
        {
            for (var i = Resources.Count - 1; i >= 0; i--)
            {
                if (Resources[i].TryGetValue(key, out var found))
                    return found;
            }
            return null;
        }
    }

    private void DrawChildren(SKCanvas canvas, XElement parent, Scope scope, CancellationToken cancellationToken)
    {
        foreach (var child in parent.Elements())
        {
            cancellationToken.ThrowIfCancellationRequested();
            switch (child.Name.LocalName)
            {
                case "Canvas":
                    if (scope.Depth < MaxDepth)
                        DrawElement(canvas, child, scope with { Depth = scope.Depth + 1 }, (c, s) => DrawChildren(c, child, WithResources(child, s), cancellationToken));
                    break;
                case "Path":
                    DrawElement(canvas, child, scope, (c, s) => DrawPath(c, child, s));
                    break;
                case "Glyphs":
                    DrawElement(canvas, child, scope, (c, s) => DrawGlyphs(c, child, s));
                    break;
                // Markup compatibility (OpenXPS): the fallback is the content every reader understands.
                // It nests like a Canvas, so it counts against the same depth: thousands of levels would overflow the stack.
                case "AlternateContent":
                    if (scope.Depth < MaxDepth && child.Elements().FirstOrDefault(e => e.Name.LocalName == "Fallback") is { } fallback)
                        DrawChildren(canvas, fallback, scope with { Depth = scope.Depth + 1 }, cancellationToken);
                    break;
            }
        }
    }

    /// <summary>
    /// Draws one element in its own coordinate frame: its RenderTransform, then its Clip, then its Opacity as a layer.
    /// </summary>
    private void DrawElement(SKCanvas canvas, XElement element, Scope scope, Action<SKCanvas, Scope> draw)
    {
        var name = element.Name.LocalName;
        // The opacity layer is a second save; restoring to the count pops both.
        var saved = canvas.Save();
        try
        {
            if (Transform(element, name + ".RenderTransform", "RenderTransform", scope) is { } transform)
                canvas.Concat(in transform);
            if (Geometry(element, name + ".Clip", "Clip", scope) is { } clip)
            {
                using (clip)
                    canvas.ClipPath(clip, antialias: true);
            }
            if (Property(element, name + ".OpacityMask", "OpacityMask", scope) is not null)
                LeftOut.Add("opacity mask");
            var opacity = Math.Clamp(Number(element.Attribute("Opacity"), 1), 0, 1);
            if (opacity <= 0)
                return;
            if (opacity < 1)
            {
                using var layer = new SKPaint { Color = SKColors.Black.WithAlpha((byte)Math.Round(opacity * 255)) };
                canvas.SaveLayer(layer);
            }
            draw(canvas, scope);
        }
        finally
        {
            canvas.RestoreToCount(saved);
        }
    }

    private void DrawPath(SKCanvas canvas, XElement path, Scope scope)
    {
        using var geometry = Geometry(path, "Path.Data", "Data", scope);
        if (geometry is null || geometry.IsEmpty)
            return;
        var bounds = geometry.Bounds;
        if (Property(path, "Path.Fill", "Fill", scope) is { } fill)
        {
            using var paint = Brush(fill, bounds, scope);
            if (paint is null)
                Outline(canvas, geometry);
            else
                canvas.DrawPath(geometry, paint);
        }
        // A stroke without thickness draws nothing: Skia would make a hairline of it.
        if (Number(path.Attribute("StrokeThickness"), 1) is var thickness and > 0 && Property(path, "Path.Stroke", "Stroke", scope) is { } stroke)
        {
            using var paint = Brush(stroke, bounds, scope);
            if (paint is null)
            {
                Outline(canvas, geometry);
                return;
            }
            paint.Style = SKPaintStyle.Stroke;
            paint.StrokeWidth = (float)thickness;
            paint.StrokeCap = (string?)path.Attribute("StrokeStartLineCap") switch
            {
                "Round" or "Triangle" => SKStrokeCap.Round,
                "Square" => SKStrokeCap.Square,
                _ => SKStrokeCap.Butt,
            };
            paint.StrokeJoin = (string?)path.Attribute("StrokeLineJoin") switch
            {
                "Round" => SKStrokeJoin.Round,
                "Bevel" => SKStrokeJoin.Bevel,
                _ => SKStrokeJoin.Miter,
            };
            paint.StrokeMiter = (float)Math.Max(1, Number(path.Attribute("StrokeMiterLimit"), 10));
            if (Numbers((string?)path.Attribute("StrokeDashArray")) is { Count: >= 2 } dashes && dashes.All(d => d >= 0) && dashes.Any(d => d > 0))
            {
                // Dashes and the offset are in multiples of the stroke's thickness.
                var unit = Math.Max(thickness, 0.01);
                var intervals = (dashes.Count % 2 == 0 ? dashes : [.. dashes, .. dashes]).Select(d => (float)(d * unit)).ToArray();
                paint.PathEffect = SKPathEffect.CreateDash(intervals, (float)(Number(path.Attribute("StrokeDashOffset"), 0) * unit));
            }
            canvas.DrawPath(geometry, paint);
        }
    }

    /// <summary>The outline of a shape whose brush can't be drawn, as a thin gray line.</summary>
    private static void Outline(SKCanvas canvas, SKPath geometry)
    {
        using var paint = new SKPaint { Color = new SKColor(0x80, 0x80, 0x80), Style = SKPaintStyle.Stroke, StrokeWidth = 0, IsAntialias = true };
        canvas.DrawPath(geometry, paint);
    }

    // ───────────────────────── Properties and resources ─────────────────────────

    /// <summary>The scope with the element's own resource dictionary (inline, or from a Source part) added.</summary>
    private Scope WithResources(XElement element, Scope scope)
    {
        var holder = element.Elements().FirstOrDefault(e => e.Name.LocalName.EndsWith(".Resources", StringComparison.Ordinal));
        var dictionary = holder?.Elements().FirstOrDefault(e => e.Name.LocalName == "ResourceDictionary");
        if (dictionary is null)
            return scope;
        var entries = new Dictionary<string, XElement>(StringComparer.Ordinal);
        // A dictionary part many Canvases share is read once (each read counts against the package's read budget).
        if (XpsPackage.Resolve(scope.BaseDir, (string?)dictionary.Attribute("Source")) is { } source
            && (_dictionaries.TryGetValue(source, out var cached) ? cached : _dictionaries[source] = LoadDictionary(source)) is { } remote)
            AddEntries(entries, remote);
        AddEntries(entries, dictionary);
        return scope with { Resources = [.. scope.Resources, entries] };
    }

    /// <summary>
    /// A dictionary part's root. Its picture references are relative to the part itself, and its brushes are used from
    /// pages in other folders, so they are made absolute here. (Fonts only occur in visual brushes, which aren't drawn.)
    /// </summary>
    private XElement? LoadDictionary(string source)
    {
        var root = _package.LoadXml(source)?.Root;
        if (root is null)
            return null;
        foreach (var reference in root.Descendants().Attributes("ImageSource"))
        {
            if (XpsPackage.Resolve(XpsPackage.DirName(source), reference.Value) is { } part)
                reference.Value = "/" + string.Join('/', part.Split('/').Select(Uri.EscapeDataString));
        }
        return root;
    }

    private static void AddEntries(Dictionary<string, XElement> entries, XElement dictionary)
    {
        foreach (var entry in dictionary.Elements())
        {
            if (entry.Attributes().FirstOrDefault(a => a.Name.LocalName == "Key")?.Value is { Length: > 0 } key)
                entries[key] = entry;
        }
    }

    /// <summary>
    /// A property given as an attribute (a value, or "{StaticResource key}") or as a property element
    /// (&lt;Path.Fill&gt;…). Returns the attribute's text, the resource's element or the property element's child.
    /// </summary>
    private static object? Property(XElement element, string propertyElement, string attribute, Scope scope)
    {
        if ((string?)element.Attribute(attribute) is { } text)
            return StaticResource(text) is { } key ? scope.Find(key) : text;
        return element.Elements().FirstOrDefault(e => e.Name.LocalName == propertyElement)?.Elements().FirstOrDefault();
    }

    private static string? StaticResource(string text)
    {
        var t = text.Trim();
        if (!t.StartsWith('{') || !t.EndsWith('}'))
            return null;
        var inner = t[1..^1].Trim();
        return inner.StartsWith("StaticResource", StringComparison.Ordinal) ? inner["StaticResource".Length..].Trim() : null;
    }

    /// <summary>A RenderTransform or brush Transform: "m11,m12,m21,m22,ox,oy" or a MatrixTransform.</summary>
    private static SKMatrix? Transform(XElement element, string propertyElement, string attribute, Scope scope) =>
        Property(element, propertyElement, attribute, scope) switch
        {
            string text => Matrix(text),
            XElement { Name.LocalName: "MatrixTransform" } m => Matrix((string?)m.Attribute("Matrix")),
            _ => null,
        };

    /// <summary>XPS matrices map a row vector: x' = x·m11 + y·m21 + ox, y' = x·m12 + y·m22 + oy.</summary>
    private static SKMatrix? Matrix(string? text) =>
        Numbers(text) is { Count: 6 } m && m.All(double.IsFinite)
            ? new SKMatrix((float)m[0], (float)m[2], (float)m[4], (float)m[1], (float)m[3], (float)m[5], 0, 0, 1)
            : null;

    // ───────────────────────── Numbers ─────────────────────────

    private static double Number(XAttribute? attribute, double fallback) =>
        attribute is not null && double.TryParse(attribute.Value.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value)
            ? value
            : fallback;

    /// <summary>Numbers separated by commas and/or white space; null when one doesn't read.</summary>
    private static List<double>? Numbers(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        var list = new List<double>();
        foreach (var token in text.Split([',', ' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (!double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
                return null;
            list.Add(value);
        }
        return list;
    }

    private static SKPoint? Point(string? text) =>
        Numbers(text) is { Count: 2 } p ? new SKPoint((float)p[0], (float)p[1]) : null;
}
