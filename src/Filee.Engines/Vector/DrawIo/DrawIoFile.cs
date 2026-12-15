// draw.io (diagrams.net) XML reader (#1220).
//
// Reads <mxfile> documents containing one or more <diagram> pages (either plain <mxGraphModel> children or compressed
// base64 → raw DEFLATE → URL-encoded XML) as well as bare <mxGraphModel> files. Resolves parent-relative coordinates
// iteratively with cycle detection and depth limits, hides cells on hidden layers/ancestors, and strips HTML labels to
// plain lines. Every read is bounded before allocation and XML DTDs/entities are prohibited.

using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Filee.Core.Conversion;

namespace Filee.Engines.Vector.DrawIo;

/// <summary>A 2D point in diagram coordinates.</summary>
internal readonly record struct DrawIoPoint(double X, double Y);

/// <summary>A parsed vertex (shape, group, container, text, or image) in absolute diagram coordinates.</summary>
internal sealed record DrawIoVertex(
    string Id,
    string? ParentId,
    double X,
    double Y,
    double Width,
    double Height,
    string Label,
    DrawIoStyle Style)
{
    public double Right => X + Width;
    public double Bottom => Y + Height;
    public double CenterX => X + Width * 0.5;
    public double CenterY => Y + Height * 0.5;
}

/// <summary>An edge label attached either directly on an edge or via a child <c>edgeLabel</c> vertex.</summary>
internal sealed record DrawIoEdgeLabel(
    string Text,
    double RelativePosition,
    double OffsetX,
    double OffsetY,
    DrawIoStyle Style);

/// <summary>A parsed connector edge between two vertices or explicit points, with waypoints in absolute coordinates.</summary>
internal sealed record DrawIoEdge(
    string Id,
    string? SourceId,
    string? TargetId,
    DrawIoPoint? SourcePoint,
    DrawIoPoint? TargetPoint,
    IReadOnlyList<DrawIoPoint> Waypoints,
    IReadOnlyList<DrawIoEdgeLabel> Labels,
    DrawIoStyle Style);

/// <summary>One diagram page from a draw.io file.</summary>
internal sealed record DrawIoPage(
    string Name,
    string? Background,
    IReadOnlyList<DrawIoVertex> Vertices,
    IReadOnlyList<DrawIoEdge> Edges,
    IReadOnlyDictionary<string, DrawIoVertex> VerticesById);

/// <summary>A parsed draw.io document holding one or more pages.</summary>
internal sealed class DrawIoFile
{
    /// <summary>Maximum input file size (16 MB), checked before reading.</summary>
    public const long MaxFileBytes = 16L * 1024 * 1024;

    /// <summary>Maximum decompressed XML payload (64 MB per diagram and total across pages).</summary>
    public const long MaxDecompressedBytes = 64L * 1024 * 1024;

    /// <summary>Maximum cells allowed in a document.</summary>
    public const int MaxCells = 100_000;

    /// <summary>Maximum pages allowed in one <c>&lt;mxfile&gt;</c>.</summary>
    public const int MaxPages = 100;

    /// <summary>Maximum parent-chain depth for nested groups and containers.</summary>
    public const int MaxParentDepth = 256;

    /// <summary>Maximum XML element nesting depth.</summary>
    public const int MaxXmlDepth = 256;

    /// <summary>Maximum absolute coordinate or dimension in diagram pixels.</summary>
    public const double MaxCoordinate = 1_000_000.0;

    /// <summary>Maximum raw label length retained per cell.</summary>
    public const int MaxLabelLength = 100_000;

    /// <summary>Maximum rendered plain-text label length per cell.</summary>
    public const int MaxPlainLabelLength = 16_384;

    /// <summary>Maximum waypoints allowed on one edge.</summary>
    public const int MaxWaypoints = 4096;

    public DrawIoFile(IReadOnlyList<DrawIoPage> pages)
    {
        Pages = pages;
    }

    public IReadOnlyList<DrawIoPage> Pages { get; }

    /// <summary>Reads a draw.io file from disk, enforcing size and structure limits.</summary>
    public static DrawIoFile Read(string path, CancellationToken ct = default)
    {
        var info = new FileInfo(path);
        if (info.Length > MaxFileBytes)
            throw new ConversionRefusedException("error.drawio_too_large", $"{info.Length / (1024 * 1024)} MB");

        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return Read(stream, ct);
    }

    /// <summary>Parses a draw.io document from XML text.</summary>
    public static DrawIoFile Parse(string xml, CancellationToken ct = default)
    {
        var bytes = Encoding.UTF8.GetBytes(xml);
        if (bytes.LongLength > MaxFileBytes)
            throw new ConversionRefusedException("error.drawio_too_large", $"{bytes.LongLength / (1024 * 1024)} MB");

        using var stream = new MemoryStream(bytes, writable: false);
        return Read(stream, ct);
    }

    /// <summary>Reads a draw.io document from a stream with strict DoS caps.</summary>
    public static DrawIoFile Read(Stream stream, CancellationToken ct = default)
    {
        if (stream.CanSeek && stream.Length > MaxFileBytes)
            throw new ConversionRefusedException("error.drawio_too_large", $"{stream.Length / (1024 * 1024)} MB");

        var bytes = ReadBoundedBytes(stream, MaxFileBytes, ct);
        if (bytes.Length == 0)
            throw new ConversionRefusedException("error.drawio_not_drawio");

        var document = LoadXmlSafe(bytes, ct);
        var root = document.Root ?? throw new ConversionRefusedException("error.drawio_not_drawio");

        var pages = new List<DrawIoPage>();
        var totalCells = 0;
        long totalDecompressed = 0;

        if (root.Name.LocalName == "mxGraphModel")
        {
            pages.Add(ParseModel(root, "Page-1", ref totalCells, ct));
            return new DrawIoFile(pages);
        }

        if (root.Name.LocalName != "mxfile")
            throw new ConversionRefusedException("error.drawio_not_drawio");

        var diagramElements = root.Elements().Where(e => e.Name.LocalName == "diagram").ToList();
        if (diagramElements.Count == 0)
            throw new ConversionRefusedException("error.drawio_not_drawio");
        if (diagramElements.Count > MaxPages)
            throw new ConversionRefusedException("error.drawio_too_large", MaxPages.ToString(CultureInfo.InvariantCulture));

        for (var i = 0; i < diagramElements.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var diagram = diagramElements[i];
            var name = diagram.Attribute("name")?.Value;
            if (string.IsNullOrWhiteSpace(name))
                name = $"Page-{i + 1}";

            var modelElement = diagram.Elements().FirstOrDefault(e => e.Name.LocalName == "mxGraphModel");
            if (modelElement is null)
            {
                var payload = diagram.Value.Trim();
                if (payload.Length == 0)
                {
                    pages.Add(new DrawIoPage(name, null, [], [], new Dictionary<string, DrawIoVertex>(StringComparer.Ordinal)));
                    continue;
                }

                modelElement = DecodeCompressedDiagram(payload, ref totalDecompressed, ct);
            }

            pages.Add(ParseModel(modelElement, name, ref totalCells, ct));
        }

        return new DrawIoFile(pages);
    }

    /// <summary>Decodes base64 → raw DEFLATE → URL-encoded XML into an <c>&lt;mxGraphModel&gt;</c> element.</summary>
    internal static XElement DecodeCompressedDiagram(string payload, ref long totalDecompressed, CancellationToken ct)
    {
        // Strip whitespace from base64 (draw.io sometimes wraps lines).
        var cleanBase64 = StripWhitespace(payload, MaxFileBytes * 2);
        if (cleanBase64.Length == 0)
            throw new ConversionRefusedException("error.drawio_not_drawio");

        byte[] compressed;
        try
        {
            compressed = Convert.FromBase64String(cleanBase64);
        }
        catch (FormatException)
        {
            throw new ConversionRefusedException("error.drawio_not_drawio");
        }

        byte[] inflated;
        try
        {
            using var input = new MemoryStream(compressed, writable: false);
            using var deflate = new DeflateStream(input, CompressionMode.Decompress);
            using var output = new MemoryStream();
            var buffer = new byte[8192];
            long diagramBytes = 0;
            int read;
            while ((read = deflate.Read(buffer, 0, buffer.Length)) > 0)
            {
                ct.ThrowIfCancellationRequested();
                diagramBytes += read;
                totalDecompressed += read;
                if (diagramBytes > MaxDecompressedBytes || totalDecompressed > MaxDecompressedBytes)
                    throw new ConversionRefusedException("error.drawio_too_large", $"{MaxDecompressedBytes / (1024 * 1024)} MB");
                output.Write(buffer, 0, read);
            }
            inflated = output.ToArray();
        }
        catch (InvalidDataException)
        {
            throw new ConversionRefusedException("error.drawio_not_drawio");
        }

        if (inflated.Length == 0)
            throw new ConversionRefusedException("error.drawio_not_drawio");

        var text = Encoding.UTF8.GetString(inflated);
        var trimmed = text.TrimStart();
        byte[] xmlBytes;
        if (trimmed.StartsWith('<'))
        {
            // Some third-party exporters deflate raw XML directly without URL-encoding.
            xmlBytes = inflated;
        }
        else
        {
            var decoded = DecodeUriComponentBounded(text, MaxDecompressedBytes);
            xmlBytes = Encoding.UTF8.GetBytes(decoded);
            if (xmlBytes.LongLength > MaxDecompressedBytes)
                throw new ConversionRefusedException("error.drawio_too_large", $"{MaxDecompressedBytes / (1024 * 1024)} MB");
        }

        var innerDoc = LoadXmlSafe(xmlBytes, ct);
        if (innerDoc.Root is not { } innerRoot || innerRoot.Name.LocalName != "mxGraphModel")
            throw new ConversionRefusedException("error.drawio_not_drawio");
        return innerRoot;
    }

    private static DrawIoPage ParseModel(XElement model, string pageName, ref int totalCells, CancellationToken ct)
    {
        var backgroundAttr = model.Attribute("background")?.Value;
        string? background;
        if (string.IsNullOrWhiteSpace(backgroundAttr))
            background = "#ffffff";
        else if (backgroundAttr.Trim().Equals("none", StringComparison.OrdinalIgnoreCase)
                 || backgroundAttr.Trim().Equals("transparent", StringComparison.OrdinalIgnoreCase))
            background = null;
        else
            background = DrawIoStyle.NormalizeColor(backgroundAttr, "#ffffff") ?? "#ffffff";

        var rootElement = model.Elements().FirstOrDefault(e => e.Name.LocalName == "root");
        if (rootElement is null)
            return new DrawIoPage(pageName, background, [], [], new Dictionary<string, DrawIoVertex>(StringComparer.Ordinal));

        var rawCells = new List<RawCell>();
        var rawById = new Dictionary<string, RawCell>(StringComparer.Ordinal);

        foreach (var child in rootElement.Elements())
        {
            ct.ThrowIfCancellationRequested();
            XElement? cellEl = null;
            string? wrapperId = null;
            string? wrapperLabel = null;

            if (child.Name.LocalName == "mxCell")
            {
                cellEl = child;
            }
            else if (child.Name.LocalName is "UserObject" or "object")
            {
                wrapperId = child.Attribute("id")?.Value;
                wrapperLabel = child.Attribute("label")?.Value;
                cellEl = child.Elements().FirstOrDefault(e => e.Name.LocalName == "mxCell");
            }

            if (cellEl is null)
                continue;

            totalCells++;
            if (totalCells > MaxCells)
                throw new ConversionRefusedException("error.drawio_too_large", MaxCells.ToString(CultureInfo.InvariantCulture));

            var id = cellEl.Attribute("id")?.Value ?? wrapperId;
            if (string.IsNullOrEmpty(id))
                id = $"__anon_{rawCells.Count}";

            var parent = cellEl.Attribute("parent")?.Value;
            var isVertex = cellEl.Attribute("vertex")?.Value == "1";
            var isEdge = cellEl.Attribute("edge")?.Value == "1";
            var visible = cellEl.Attribute("visible")?.Value != "0";
            var rawValue = cellEl.Attribute("value")?.Value ?? wrapperLabel ?? string.Empty;
            if (rawValue.Length > MaxLabelLength)
                rawValue = rawValue[..MaxLabelLength];

            var styleStr = cellEl.Attribute("style")?.Value;
            var source = cellEl.Attribute("source")?.Value;
            var target = cellEl.Attribute("target")?.Value;

            var geomEl = cellEl.Elements().FirstOrDefault(e => e.Name.LocalName == "mxGeometry");
            var geom = ParseGeometry(geomEl);

            var rawCell = new RawCell(id, parent, isVertex, isEdge, visible, rawValue, styleStr, source, target, geom);
            rawCells.Add(rawCell);
            rawById[id] = rawCell;
        }

        // Resolve visibility and accumulated parent offsets iteratively with cycle detection and depth cap.
        var resolved = ResolveHierarchy(rawCells, rawById, ct);

        // Separate vertices, attached edge labels, and edges while preserving document z-order.
        var vertices = new List<DrawIoVertex>();
        var verticesById = new Dictionary<string, DrawIoVertex>(StringComparer.Ordinal);
        var attachedEdgeLabels = new Dictionary<string, List<DrawIoEdgeLabel>>(StringComparer.Ordinal);

        for (var i = 0; i < rawCells.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var cell = rawCells[i];
            var state = resolved[i];
            if (!state.Visible || !cell.IsVertex)
                continue;

            var style = DrawIoStyle.Parse(cell.Style, isEdge: false);
            var label = FormatLabel(cell.Value, style.Html);

            // A relative vertex whose parent is an edge is an edge label (e.g. style="edgeLabel;...").
            if (cell.Geometry.Relative
                && cell.ParentId is not null
                && rawById.TryGetValue(cell.ParentId, out var parentCell)
                && parentCell.IsEdge)
            {
                if (label.Length > 0)
                {
                    if (!attachedEdgeLabels.TryGetValue(cell.ParentId, out var list))
                        attachedEdgeLabels[cell.ParentId] = list = [];
                    var ox = cell.Geometry.Offset?.X ?? 0;
                    var oy = cell.Geometry.Offset?.Y ?? 0;
                    list.Add(new DrawIoEdgeLabel(label, Math.Clamp(cell.Geometry.X, -1, 1), ox, oy, style));
                }
                continue;
            }

            if (cell.Geometry.Width < 0 || cell.Geometry.Height < 0)
                continue;

            var vertex = new DrawIoVertex(
                cell.Id,
                cell.ParentId,
                state.AbsX,
                state.AbsY,
                cell.Geometry.Width,
                cell.Geometry.Height,
                label,
                style);

            vertices.Add(vertex);
            verticesById[vertex.Id] = vertex;
        }

        var edges = new List<DrawIoEdge>();
        for (var i = 0; i < rawCells.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var cell = rawCells[i];
            var state = resolved[i];
            if (!state.Visible || !cell.IsEdge)
                continue;

            var style = DrawIoStyle.Parse(cell.Style, isEdge: true);
            var offsetX = state.ParentAbsX;
            var offsetY = state.ParentAbsY;

            DrawIoPoint? sourcePoint = cell.Geometry.SourcePoint is { } sp
                ? CheckedPoint(sp.X + offsetX, sp.Y + offsetY)
                : null;
            DrawIoPoint? targetPoint = cell.Geometry.TargetPoint is { } tp
                ? CheckedPoint(tp.X + offsetX, tp.Y + offsetY)
                : null;

            var waypoints = new List<DrawIoPoint>(cell.Geometry.Waypoints.Count);
            foreach (var wp in cell.Geometry.Waypoints)
                waypoints.Add(CheckedPoint(wp.X + offsetX, wp.Y + offsetY));

            var labels = new List<DrawIoEdgeLabel>();
            var ownLabel = FormatLabel(cell.Value, style.Html);
            if (ownLabel.Length > 0)
            {
                var ox = cell.Geometry.Offset?.X ?? 0;
                var oy = cell.Geometry.Offset?.Y ?? 0;
                // Where along the line: x runs from -1 (source) to 1 (target), 0 is the middle.
                var along = cell.Geometry.Relative ? Math.Clamp(cell.Geometry.X, -1, 1) : 0;
                labels.Add(new DrawIoEdgeLabel(ownLabel, along, ox, oy, style));
            }
            if (attachedEdgeLabels.TryGetValue(cell.Id, out var childLabels))
                labels.AddRange(childLabels);

            edges.Add(new DrawIoEdge(cell.Id, cell.SourceId, cell.TargetId, sourcePoint, targetPoint, waypoints, labels, style));
        }

        return new DrawIoPage(pageName, background, vertices, edges, verticesById);
    }

    private static ResolvedCell[] ResolveHierarchy(
        List<RawCell> cells,
        Dictionary<string, RawCell> byId,
        CancellationToken ct)
    {
        var indexById = new Dictionary<string, int>(cells.Count, StringComparer.Ordinal);
        for (var i = 0; i < cells.Count; i++)
            indexById[cells[i].Id] = i;

        var state = new byte[cells.Count]; // 0 = unvisited, 1 = visiting, 2 = resolved
        var result = new ResolvedCell[cells.Count];
        var chain = new List<int>(16);

        for (var i = 0; i < cells.Count; i++)
        {
            if (state[i] == 2)
                continue;

            ct.ThrowIfCancellationRequested();
            chain.Clear();
            var current = i;

            while (true)
            {
                if (state[current] == 1)
                    throw new ConversionRefusedException("error.drawio_not_drawio");
                if (state[current] == 2)
                    break;

                if (chain.Count >= MaxParentDepth)
                    throw new ConversionRefusedException("error.drawio_too_large", MaxParentDepth.ToString(CultureInfo.InvariantCulture));

                state[current] = 1;
                chain.Add(current);

                var parentId = cells[current].ParentId;
                if (string.IsNullOrEmpty(parentId) || !indexById.TryGetValue(parentId, out var parentIndex))
                    break;

                current = parentIndex;
            }

            // Unwind from the highest newly visited ancestor down to the leaf cell.
            for (var k = chain.Count - 1; k >= 0; k--)
            {
                var idx = chain[k];
                var cell = cells[idx];
                var parentId = cell.ParentId;

                var visible = cell.Visible;
                double parentAbsX = 0;
                double parentAbsY = 0;
                double parentW = 0;
                double parentH = 0;
                var parentIsVertex = false;
                var depth = 0;

                if (!string.IsNullOrEmpty(parentId) && indexById.TryGetValue(parentId, out var parentIdx))
                {
                    var parentResolved = result[parentIdx];
                    depth = parentResolved.Depth + 1;
                    if (depth > MaxParentDepth)
                        throw new ConversionRefusedException("error.drawio_too_large", MaxParentDepth.ToString(CultureInfo.InvariantCulture));
                    visible &= parentResolved.Visible;
                    parentAbsX = parentResolved.AbsX;
                    parentAbsY = parentResolved.AbsY;
                    parentW = cells[parentIdx].Geometry.Width;
                    parentH = cells[parentIdx].Geometry.Height;
                    parentIsVertex = cells[parentIdx].IsVertex;
                }

                double absX;
                double absY;
                if (cell.IsVertex)
                {
                    if (cell.Geometry.Relative && parentIsVertex)
                    {
                        var ox = cell.Geometry.Offset?.X ?? 0;
                        var oy = cell.Geometry.Offset?.Y ?? 0;
                        absX = parentAbsX + cell.Geometry.X * parentW + ox;
                        absY = parentAbsY + cell.Geometry.Y * parentH + oy;
                    }
                    else
                    {
                        absX = parentAbsX + cell.Geometry.X;
                        absY = parentAbsY + cell.Geometry.Y;
                    }
                    EnsureCoordinate(absX);
                    EnsureCoordinate(absY);
                    EnsureCoordinate(absX + cell.Geometry.Width);
                    EnsureCoordinate(absY + cell.Geometry.Height);
                }
                else
                {
                    // Root, layer, or edge: carry parent offset.
                    absX = parentAbsX;
                    absY = parentAbsY;
                }

                result[idx] = new ResolvedCell(visible, absX, absY, parentAbsX, parentAbsY, depth);
                state[idx] = 2;
            }
        }

        return result;
    }

    private static RawGeometry ParseGeometry(XElement? geom)
    {
        if (geom is null)
            return new RawGeometry(0, 0, 0, 0, false, null, null, null, []);

        var x = ParseCoordAttr(geom, "x", 0);
        var y = ParseCoordAttr(geom, "y", 0);
        var width = ParseCoordAttr(geom, "width", 0);
        var height = ParseCoordAttr(geom, "height", 0);
        var relative = geom.Attribute("relative")?.Value == "1";

        DrawIoPoint? sourcePoint = null;
        DrawIoPoint? targetPoint = null;
        DrawIoPoint? offset = null;
        var waypoints = new List<DrawIoPoint>();

        foreach (var child in geom.Elements())
        {
            if (child.Name.LocalName == "mxPoint")
            {
                var role = child.Attribute("as")?.Value;
                var pt = new DrawIoPoint(ParseCoordAttr(child, "x", 0), ParseCoordAttr(child, "y", 0));
                switch (role)
                {
                    case "sourcePoint":
                        sourcePoint = pt;
                        break;
                    case "targetPoint":
                        targetPoint = pt;
                        break;
                    case "offset":
                        offset = pt;
                        break;
                }
            }
            else if (child.Name.LocalName == "Array" && child.Attribute("as")?.Value == "points")
            {
                foreach (var ptEl in child.Elements())
                {
                    if (ptEl.Name.LocalName != "mxPoint")
                        continue;
                    if (waypoints.Count >= MaxWaypoints)
                        throw new ConversionRefusedException("error.drawio_too_large", MaxWaypoints.ToString(CultureInfo.InvariantCulture));
                    waypoints.Add(new DrawIoPoint(ParseCoordAttr(ptEl, "x", 0), ParseCoordAttr(ptEl, "y", 0)));
                }
            }
        }

        return new RawGeometry(x, y, width, height, relative, sourcePoint, targetPoint, offset, waypoints);
    }

    private static double ParseCoordAttr(XElement element, string name, double fallback)
    {
        var attr = element.Attribute(name);
        if (attr is null || string.IsNullOrWhiteSpace(attr.Value))
            return fallback;
        if (!double.TryParse(attr.Value.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
            throw new ConversionRefusedException("error.drawio_not_drawio");
        EnsureCoordinate(value);
        return value;
    }

    private static void EnsureCoordinate(double value)
    {
        if (!double.IsFinite(value) || Math.Abs(value) > MaxCoordinate)
            throw new ConversionRefusedException("error.drawio_not_drawio");
    }

    private static DrawIoPoint CheckedPoint(double x, double y)
    {
        EnsureCoordinate(x);
        EnsureCoordinate(y);
        return new DrawIoPoint(x, y);
    }

    /// <summary>
    /// Converts a draw.io cell label to plain text with <c>\n</c> line breaks. When <paramref name="isHtml"/> is true,
    /// converts <c>&lt;br&gt;</c> and block tags (<c>&lt;div&gt;</c>, <c>&lt;p&gt;</c>, <c>&lt;li&gt;</c>, …) into line
    /// breaks, strips tags (and any <c>&lt;style&gt;</c>/<c>&lt;script&gt;</c> blocks), and decodes HTML entities.
    /// </summary>
    internal static string FormatLabel(string raw, bool isHtml)
    {
        if (string.IsNullOrEmpty(raw))
            return string.Empty;

        if (!isHtml)
        {
            var plain = raw.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
            return plain.Length > MaxPlainLabelLength ? plain[..MaxPlainLabelLength] : plain;
        }

        var sb = new StringBuilder(Math.Min(raw.Length, MaxPlainLabelLength));
        var i = 0;
        var lastWasBreak = false;
        var hasContent = false;

        while (i < raw.Length && sb.Length < MaxPlainLabelLength)
        {
            if (raw[i] == '<')
            {
                var close = raw.IndexOf('>', i + 1);
                if (close < 0)
                {
                    // Unterminated '<': treat literally.
                    sb.Append(raw[i++]);
                    hasContent = true;
                    lastWasBreak = false;
                    continue;
                }

                var tagContent = raw.AsSpan(i + 1, close - i - 1).Trim();
                var isClosing = tagContent.Length > 0 && tagContent[0] == '/';
                var nameSpan = isClosing ? tagContent[1..].TrimStart() : tagContent;
                var nameEnd = 0;
                while (nameEnd < nameSpan.Length && (char.IsAsciiLetterOrDigit(nameSpan[nameEnd]) || nameSpan[nameEnd] == '-'))
                    nameEnd++;
                var tagName = nameSpan[..nameEnd].ToString().ToLowerInvariant();

                // Skip <style>...</style> and <script>...</script> bodies entirely.
                if (!isClosing && tagName is "style" or "script")
                {
                    var endTag = $"</{tagName}>";
                    var endIdx = raw.IndexOf(endTag, close + 1, StringComparison.OrdinalIgnoreCase);
                    i = endIdx >= 0 ? endIdx + endTag.Length : raw.Length;
                    continue;
                }

                if (tagName == "br")
                {
                    sb.Append('\n');
                    lastWasBreak = true;
                }
                else if (tagName is "div" or "p" or "li" or "tr" or "h1" or "h2" or "h3" or "h4" or "h5" or "h6" or "blockquote")
                {
                    // Insert a single line break between blocks, never doubling on </div><div> or adding a leading newline.
                    if (hasContent && !lastWasBreak)
                    {
                        sb.Append('\n');
                        lastWasBreak = true;
                    }
                }

                i = close + 1;
                continue;
            }

            if (raw[i] == '&')
            {
                var semi = raw.IndexOf(';', i + 1);
                if (semi > i && semi - i <= 12)
                {
                    var entity = raw[i..(semi + 1)];
                    var decoded = entity.Equals("&nbsp;", StringComparison.OrdinalIgnoreCase)
                        ? " "
                        : WebUtility.HtmlDecode(entity);
                    sb.Append(decoded);
                    hasContent = true;
                    lastWasBreak = false;
                    i = semi + 1;
                    continue;
                }
            }

            var ch = raw[i++];
            if (ch == '\r')
                continue;
            if (ch == '\n')
            {
                // Whitespace newlines in HTML source act as spaces unless no text precedes them.
                if (hasContent && !lastWasBreak && sb.Length > 0 && sb[^1] != ' ')
                    sb.Append(' ');
                continue;
            }
            sb.Append(ch);
            hasContent = true;
            lastWasBreak = false;
        }

        // Drop a trailing newline left by a closing </div></p>.
        while (sb.Length > 0 && sb[^1] == '\n' && raw.TrimEnd().EndsWith('>'))
        {
            // Keep explicit trailing <br> breaks; strip only block-closing newlines.
            if (raw.TrimEnd().EndsWith("<br>", StringComparison.OrdinalIgnoreCase)
                || raw.TrimEnd().EndsWith("<br/>", StringComparison.OrdinalIgnoreCase)
                || raw.TrimEnd().EndsWith("<br />", StringComparison.OrdinalIgnoreCase))
                break;
            sb.Length--;
            break;
        }

        return sb.ToString();
    }

    /// <summary>Decodes a JS <c>encodeURIComponent</c> string to UTF-8 text without turning <c>+</c> into space.</summary>
    internal static string DecodeUriComponentBounded(string input, long maxBytes)
    {
        var bytes = new List<byte>(Math.Min(input.Length, 4096));
        for (var i = 0; i < input.Length; i++)
        {
            if (bytes.Count >= maxBytes)
                throw new ConversionRefusedException("error.drawio_too_large", $"{maxBytes / (1024 * 1024)} MB");

            var ch = input[i];
            if (ch == '%')
            {
                if (i + 2 >= input.Length
                    || !TryHexValue(input[i + 1], out var hi)
                    || !TryHexValue(input[i + 2], out var lo))
                    throw new ConversionRefusedException("error.drawio_not_drawio");
                bytes.Add((byte)((hi << 4) | lo));
                i += 2;
            }
            else if (ch < 0x80)
            {
                bytes.Add((byte)ch);
            }
            else
            {
                var step = char.IsSurrogatePair(input, i) ? 2 : 1;
                var encoded = Encoding.UTF8.GetBytes(input.Substring(i, step));
                if (bytes.Count + encoded.Length > maxBytes)
                    throw new ConversionRefusedException("error.drawio_too_large", $"{maxBytes / (1024 * 1024)} MB");
                bytes.AddRange(encoded);
                i += step - 1;
            }
        }
        return Encoding.UTF8.GetString(bytes.ToArray());
    }

    private static bool TryHexValue(char c, out int value)
    {
        if (c is >= '0' and <= '9')
        {
            value = c - '0';
            return true;
        }
        if (c is >= 'a' and <= 'f')
        {
            value = c - 'a' + 10;
            return true;
        }
        if (c is >= 'A' and <= 'F')
        {
            value = c - 'A' + 10;
            return true;
        }
        value = 0;
        return false;
    }

    private static string StripWhitespace(string text, long maxLength)
    {
        var sb = new StringBuilder(Math.Min(text.Length, 4096));
        foreach (var ch in text)
        {
            if (char.IsWhiteSpace(ch))
                continue;
            if (sb.Length >= maxLength)
                throw new ConversionRefusedException("error.drawio_too_large", $"{MaxFileBytes / (1024 * 1024)} MB");
            sb.Append(ch);
        }
        return sb.ToString();
    }

    private static byte[] ReadBoundedBytes(Stream stream, long maxBytes, CancellationToken ct)
    {
        using var output = new MemoryStream();
        var buffer = new byte[8192];
        long total = 0;
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            ct.ThrowIfCancellationRequested();
            total += read;
            if (total > maxBytes)
                throw new ConversionRefusedException("error.drawio_too_large", $"{maxBytes / (1024 * 1024)} MB");
            output.Write(buffer, 0, read);
        }
        return output.ToArray();
    }

    private static XDocument LoadXmlSafe(byte[] bytes, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true,
            MaxCharactersInDocument = MaxDecompressedBytes,
            MaxCharactersFromEntities = 0,
        };

        try
        {
            using var ms = new MemoryStream(bytes, writable: false);
            using var inner = XmlReader.Create(ms, settings);
            using var reader = new DepthLimitedReader(inner, MaxXmlDepth);
            return XDocument.Load(reader, LoadOptions.None);
        }
        catch (ConversionRefusedException)
        {
            throw;
        }
        catch (XmlException)
        {
            throw new ConversionRefusedException("error.drawio_not_drawio");
        }
    }

    private sealed class DepthLimitedReader(XmlReader inner, int maxDepth) : XmlReader
    {
        public override bool Read()
        {
            if (!inner.Read())
                return false;
            if (inner.NodeType == XmlNodeType.Element && inner.Depth >= maxDepth)
                throw new ConversionRefusedException("error.drawio_too_large", maxDepth.ToString(CultureInfo.InvariantCulture));
            return true;
        }

        public override XmlNodeType NodeType => inner.NodeType;
        public override string LocalName => inner.LocalName;
        public override string NamespaceURI => inner.NamespaceURI;
        public override string Prefix => inner.Prefix;
        public override string Name => inner.Name;
        public override string Value => inner.Value;
        public override bool HasValue => inner.HasValue;
        public override int Depth => inner.Depth;
        public override string BaseURI => inner.BaseURI;
        public override bool IsEmptyElement => inner.IsEmptyElement;
        public override bool IsDefault => inner.IsDefault;
        public override XmlSpace XmlSpace => inner.XmlSpace;
        public override string XmlLang => inner.XmlLang;
        public override int AttributeCount => inner.AttributeCount;
        public override bool EOF => inner.EOF;
        public override ReadState ReadState => inner.ReadState;
        public override XmlNameTable NameTable => inner.NameTable;
        public override XmlReaderSettings? Settings => inner.Settings;
        public override string? GetAttribute(string name) => inner.GetAttribute(name);
        public override string? GetAttribute(string name, string? namespaceURI) => inner.GetAttribute(name, namespaceURI);
        public override string GetAttribute(int i) => inner.GetAttribute(i);
        public override bool MoveToAttribute(string name) => inner.MoveToAttribute(name);
        public override bool MoveToAttribute(string name, string? ns) => inner.MoveToAttribute(name, ns);
        public override void MoveToAttribute(int i) => inner.MoveToAttribute(i);
        public override bool MoveToFirstAttribute() => inner.MoveToFirstAttribute();
        public override bool MoveToNextAttribute() => inner.MoveToNextAttribute();
        public override bool MoveToElement() => inner.MoveToElement();
        public override bool ReadAttributeValue() => inner.ReadAttributeValue();
        public override string? LookupNamespace(string prefix) => inner.LookupNamespace(prefix);
        public override void ResolveEntity() => inner.ResolveEntity();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                inner.Dispose();
            base.Dispose(disposing);
        }
    }

    private sealed record RawGeometry(
        double X,
        double Y,
        double Width,
        double Height,
        bool Relative,
        DrawIoPoint? SourcePoint,
        DrawIoPoint? TargetPoint,
        DrawIoPoint? Offset,
        List<DrawIoPoint> Waypoints);

    private sealed record RawCell(
        string Id,
        string? ParentId,
        bool IsVertex,
        bool IsEdge,
        bool Visible,
        string Value,
        string? Style,
        string? SourceId,
        string? TargetId,
        RawGeometry Geometry);

    private readonly record struct ResolvedCell(
        bool Visible,
        double AbsX,
        double AbsY,
        double ParentAbsX,
        double ParentAbsY,
        int Depth);
}
