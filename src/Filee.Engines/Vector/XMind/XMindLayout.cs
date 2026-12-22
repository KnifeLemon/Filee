// Lays out an XMindWorkbook into positioned topic boxes, curved branch connectors, detached topic rows, dashed
// relationship arcs and stacked multi-sheet sections. Text is measured with CadFonts / CanvasFonts so CJK and Latin
// lines wrap cleanly and never overflow their boxes.

using System.Globalization;
using System.Text;
using Filee.Core.Conversion;
using Filee.Engines.Cad;
using Filee.Engines.Vector.Canvas;
using SkiaSharp;

namespace Filee.Engines.Vector.XMind;

/// <summary>Computes 2D geometry for an <see cref="XMindWorkbook"/>.</summary>
internal static class XMindLayout
{
    /// <summary>Maximum canvas width or height in CSS pixels before refusing as too large.</summary>
    public const double MaxCanvasDimension = 200_000;

    private const double OuterMargin = 36;
    private const double SheetGap = 56;
    private const double SheetHeaderHeight = 36;
    private const double SheetHeaderFontSize = 18;

    private const double RootFontSize = 19;
    private const double MainFontSize = 15;
    private const double SubFontSize = 13;
    private const double DetachedRootFontSize = 14;
    private const double MetaFontSize = 10.5;
    private const double RelFontSize = 11.5;

    private const double RootMaxTextWidth = 340;
    private const double MainMaxTextWidth = 270;
    private const double SubMaxTextWidth = 240;
    private const double RelMaxTextWidth = 200;

    private const int MaxTitleLines = 8;
    private const int MaxLabelRows = 2;
    private const int MaxRelLines = 2;

    private const double LineHeightRatio = 1.35;
    private const double MinTopicWidth = 56;

    private const double RootHGap = 54;
    private const double BranchHGap = 40;
    private const double SiblingVGap = 14;
    private const double OrgHGap = 22;
    private const double OrgVGap = 40;

    private const double DetachedTopGap = 44;
    private const double DetachedHGap = 28;
    private const double DetachedRowGap = 24;

    private const double ImageBoxWidth = 54;
    private const double ImageBoxHeight = 26;
    private const double NoteBadgeSpace = 20;
    private const double LabelPillHeight = 18;
    private const double LabelPillPadX = 6;
    private const double LabelGap = 4;
    private const double SectionGap = 6;

    private const string DefaultCanvasBackground = "#FFFFFF";
    private const string RootDefaultFill = "#1E3A8A";
    private const string RootDefaultStroke = "#1E3A8A";
    private const string RootDefaultText = "#FFFFFF";
    private const string DarkText = "#1E293B";
    private const string BodyText = "#334155";
    private const string SubBorder = "#CBD5E1";
    private const string DetachedFill = "#F8FAFC";
    private const string DetachedStroke = "#64748B";
    private const string DefaultRelColor = "#64748B";

    /// <summary>Neutral-friendly branch accent colours assigned round-robin to main topics without custom colours.</summary>
    private static readonly string[] BranchPalette =
    [
        "#2563EB", // blue
        "#0D9488", // teal
        "#D97706", // amber
        "#DC2626", // red
        "#7C3AED", // violet
        "#16A34A", // green
    ];

    /// <summary>Lays out every sheet of <paramref name="workbook"/> into one combined drawing.</summary>
    public static DocumentLayout Build(XMindWorkbook workbook, CancellationToken ct = default)
    {
        var laidSheets = new List<LaidSheet>(workbook.Sheets.Count);
        var showHeaders = workbook.Sheets.Count > 1;

        for (var i = 0; i < workbook.Sheets.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            laidSheets.Add(LayoutSheet(workbook.Sheets[i], i + 1, showHeaders, ct));
        }

        double maxContentWidth = 0;
        foreach (var sheet in laidSheets)
            maxContentWidth = Math.Max(maxContentWidth, sheet.Width);

        var placedSheets = new List<PlacedSheet>(laidSheets.Count);
        var cursorY = OuterMargin;

        for (var i = 0; i < laidSheets.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var sheet = laidSheets[i];
            var dividerY = i > 0 ? cursorY - SheetGap / 2.0 : (double?)null;
            var offsetX = OuterMargin + (maxContentWidth - sheet.Width) / 2.0;

            double? headerY = null;
            if (showHeaders)
            {
                headerY = cursorY;
                cursorY += SheetHeaderHeight;
            }

            placedSheets.Add(new PlacedSheet(
                sheet,
                OffsetX: offsetX,
                OffsetY: cursorY,
                HeaderX: OuterMargin,
                HeaderY: headerY,
                DividerY: dividerY));

            cursorY += sheet.Height;
            if (i + 1 < laidSheets.Count)
                cursorY += SheetGap;
        }

        var totalWidth = Math.Max(120, maxContentWidth + 2 * OuterMargin);
        var totalHeight = Math.Max(120, cursorY + OuterMargin);

        if (!double.IsFinite(totalWidth) || !double.IsFinite(totalHeight)
            || totalWidth > MaxCanvasDimension || totalHeight > MaxCanvasDimension)
        {
            throw new ConversionRefusedException("error.document_too_large", $"drawing size {totalWidth:0}x{totalHeight:0}");
        }

        var background = workbook.Sheets.Count == 1
            ? workbook.Sheets[0].Style?.Fill ?? DefaultCanvasBackground
            : DefaultCanvasBackground;

        return new DocumentLayout(totalWidth, totalHeight, background, placedSheets);
    }

    // ───────────────────────── Single sheet layout ─────────────────────────

    private static LaidSheet LayoutSheet(XMindSheet sheet, int sheetNumber, bool showHeader, CancellationToken ct)
    {
        var rootNode = MeasureTree(sheet.Root, depth: 0, branchColor: null, isDetached: false, ct);
        var topics = new List<PlacedTopic>();
        var connectors = new List<PlacedConnector>();
        var byId = new Dictionary<string, PlacedTopic>(StringComparer.Ordinal);

        if (sheet.Structure == XMindStructure.OrgChartDown)
            PlaceOrgChart(rootNode, topics, connectors, byId, ct);
        else
            PlaceHorizontalMap(rootNode, sheet.Structure, topics, connectors, byId, ct);

        // Compute main map extents before placing detached topics underneath.
        var (minX, minY, maxX, maxY) = BoundsOf(topics);

        // Lay out detached topics in a horizontal row (wrapping if wide) below the main map.
        if (sheet.Detached.Count > 0)
        {
            var mainWidth = Math.Max(1000, maxX - minX);
            var rowX = minX;
            var rowY = maxY + DetachedTopGap;
            double rowHeight = 0;

            foreach (var detachedTopic in sheet.Detached)
            {
                ct.ThrowIfCancellationRequested();
                var detachedNode = MeasureTree(detachedTopic, depth: 0, branchColor: DetachedStroke, isDetached: true, ct);
                ComputeHorizontalSubtreeMetrics(detachedNode);
                var subtreeWidth = ComputeHorizontalSubtreeWidth(detachedNode);

                if (rowX > minX && (rowX - minX) + subtreeWidth > mainWidth)
                {
                    rowX = minX;
                    rowY += rowHeight + DetachedRowGap;
                    rowHeight = 0;
                }

                PlaceHorizontalSubtree(detachedNode, rowX, rowY, dir: 1, topics, connectors, byId, ct);
                rowX += subtreeWidth + DetachedHGap;
                rowHeight = Math.Max(rowHeight, detachedNode.SubtreeHeight);
            }
        }

        // Lay out relationships between topics present on this sheet.
        var relationships = new List<PlacedRelationship>();
        foreach (var rel in sheet.Relationships)
        {
            ct.ThrowIfCancellationRequested();
            if (!byId.TryGetValue(rel.End1Id, out var from) || !byId.TryGetValue(rel.End2Id, out var to))
                continue;
            if (ReferenceEquals(from, to))
                continue;
            relationships.Add(BuildRelationship(rel, from, to));
        }

        // Compute final tight bounds including detached subtrees and relationship arcs/labels.
        (minX, minY, maxX, maxY) = BoundsOf(topics);
        foreach (var rel in relationships)
        {
            minX = Math.Min(minX, Math.Min(rel.ControlX, rel.LabelX));
            maxX = Math.Max(maxX, Math.Max(rel.ControlX, rel.LabelX + rel.LabelWidth));
            minY = Math.Min(minY, Math.Min(rel.ControlY, rel.LabelY));
            maxY = Math.Max(maxY, Math.Max(rel.ControlY, rel.LabelY + rel.LabelHeight));
        }

        // Normalize coordinates so the sheet starts at (0, 0).
        var shiftX = -minX;
        var shiftY = -minY;
        var normalizedTopics = topics.Select(t => t with { X = t.X + shiftX, Y = t.Y + shiftY }).ToList();
        var normalizedConnectors = connectors.Select(c => c with
        {
            X1 = c.X1 + shiftX,
            Y1 = c.Y1 + shiftY,
            Cx1 = c.Cx1 + shiftX,
            Cy1 = c.Cy1 + shiftY,
            Cx2 = c.Cx2 + shiftX,
            Cy2 = c.Cy2 + shiftY,
            X2 = c.X2 + shiftX,
            Y2 = c.Y2 + shiftY,
        }).ToList();
        var normalizedRelationships = relationships.Select(r => r with
        {
            X1 = r.X1 + shiftX,
            Y1 = r.Y1 + shiftY,
            ControlX = r.ControlX + shiftX,
            ControlY = r.ControlY + shiftY,
            X2 = r.X2 + shiftX,
            Y2 = r.Y2 + shiftY,
            LabelX = r.LabelX + shiftX,
            LabelY = r.LabelY + shiftY,
        }).ToList();

        MeasuredLine? headerLine = null;
        var sheetWidth = Math.Max(MinTopicWidth, maxX - minX);
        var sheetHeight = Math.Max(40, maxY - minY);

        if (showHeader)
        {
            var headerText = string.IsNullOrWhiteSpace(sheet.Title) ? $"Sheet {sheetNumber}" : sheet.Title;
            var face = CadFonts.Resolve(null, bold: true, italic: false);
            var runs = CanvasFonts.Layout(headerText, face);
            var w = runs.Sum(r => r.Advance) * SheetHeaderFontSize;
            headerLine = new MeasuredLine(runs, w);
            sheetWidth = Math.Max(sheetWidth, w);
        }

        return new LaidSheet(
            sheet.Title,
            sheet.Style?.Fill,
            sheetWidth,
            sheetHeight,
            headerLine,
            normalizedTopics,
            normalizedConnectors,
            normalizedRelationships);
    }

    private static (double MinX, double MinY, double MaxX, double MaxY) BoundsOf(List<PlacedTopic> topics)
    {
        if (topics.Count == 0)
            return (0, 0, MinTopicWidth, 40);
        double minX = double.PositiveInfinity, minY = double.PositiveInfinity;
        double maxX = double.NegativeInfinity, maxY = double.NegativeInfinity;
        foreach (var t in topics)
        {
            minX = Math.Min(minX, t.X);
            minY = Math.Min(minY, t.Y);
            maxX = Math.Max(maxX, t.Right);
            maxY = Math.Max(maxY, t.Bottom);
        }
        return (minX, minY, maxX, maxY);
    }

    // ───────────────────────── Horizontal & balanced map placement ─────────────────────────

    private static void PlaceHorizontalMap(
        MeasuredNode root,
        XMindStructure structure,
        List<PlacedTopic> topics,
        List<PlacedConnector> connectors,
        Dictionary<string, PlacedTopic> byId,
        CancellationToken ct)
    {
        foreach (var child in root.Children)
            ComputeHorizontalSubtreeMetrics(child);

        var rightChildren = new List<MeasuredNode>();
        var leftChildren = new List<MeasuredNode>();

        if (structure == XMindStructure.LogicRight)
        {
            rightChildren.AddRange(root.Children);
        }
        else if (structure == XMindStructure.LogicLeft)
        {
            leftChildren.AddRange(root.Children);
        }
        else
        {
            // Balanced mind map: greedily place each main branch on whichever side has less height so far.
            double rightHeight = 0;
            double leftHeight = 0;
            foreach (var child in root.Children)
            {
                if (rightHeight <= leftHeight)
                {
                    rightChildren.Add(child);
                    rightHeight += child.SubtreeHeight + (rightChildren.Count > 1 ? SiblingVGap : 0);
                }
                else
                {
                    leftChildren.Add(child);
                    leftHeight += child.SubtreeHeight + (leftChildren.Count > 1 ? SiblingVGap : 0);
                }
            }
        }

        var rootPlaced = root.ToPlaced(-root.Width / 2.0, -root.Height / 2.0);
        AddPlaced(rootPlaced, topics, byId);

        PlaceBranchList(rootPlaced, rightChildren, dir: 1, topics, connectors, byId, ct);
        PlaceBranchList(rootPlaced, leftChildren, dir: -1, topics, connectors, byId, ct);
    }

    private static void PlaceBranchList(
        PlacedTopic rootPlaced,
        List<MeasuredNode> branches,
        int dir,
        List<PlacedTopic> topics,
        List<PlacedConnector> connectors,
        Dictionary<string, PlacedTopic> byId,
        CancellationToken ct)
    {
        if (branches.Count == 0)
            return;

        var totalHeight = branches.Sum(b => b.SubtreeHeight) + (branches.Count - 1) * SiblingVGap;
        var y = rootPlaced.CenterY - totalHeight / 2.0;
        var startX = dir > 0 ? rootPlaced.Right + RootHGap : rootPlaced.Left - RootHGap;

        foreach (var branch in branches)
        {
            ct.ThrowIfCancellationRequested();
            var childPlaced = PlaceHorizontalSubtree(branch, startX, y, dir, topics, connectors, byId, ct);
            var x1 = dir > 0 ? rootPlaced.Right : rootPlaced.Left;
            var x2 = dir > 0 ? childPlaced.Left : childPlaced.Right;
            var midX = (x1 + x2) / 2.0;
            connectors.Add(new PlacedConnector(
                x1, rootPlaced.CenterY,
                midX, rootPlaced.CenterY,
                midX, childPlaced.CenterY,
                x2, childPlaced.CenterY,
                branch.ConnectorColor,
                StrokeWidth: 2.2));
            y += branch.SubtreeHeight + SiblingVGap;
        }
    }

    private static void ComputeHorizontalSubtreeMetrics(MeasuredNode node)
    {
        if (node.Children.Count == 0)
        {
            node.SubtreeHeight = node.Height;
            return;
        }
        double sum = 0;
        foreach (var child in node.Children)
        {
            ComputeHorizontalSubtreeMetrics(child);
            sum += child.SubtreeHeight;
        }
        sum += (node.Children.Count - 1) * SiblingVGap;
        node.SubtreeHeight = Math.Max(node.Height, sum);
    }

    private static double ComputeHorizontalSubtreeWidth(MeasuredNode node)
    {
        if (node.Children.Count == 0)
            return node.Width;
        double maxChild = 0;
        foreach (var child in node.Children)
            maxChild = Math.Max(maxChild, ComputeHorizontalSubtreeWidth(child));
        return node.Width + BranchHGap + maxChild;
    }

    private static PlacedTopic PlaceHorizontalSubtree(
        MeasuredNode node,
        double anchorX,
        double topY,
        int dir,
        List<PlacedTopic> topics,
        List<PlacedConnector> connectors,
        Dictionary<string, PlacedTopic> byId,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var boxX = dir > 0 ? anchorX : anchorX - node.Width;
        var boxY = topY + (node.SubtreeHeight - node.Height) / 2.0;
        var placed = node.ToPlaced(boxX, boxY);
        AddPlaced(placed, topics, byId);

        if (node.Children.Count == 0)
            return placed;

        var childrenHeight = node.Children.Sum(c => c.SubtreeHeight) + (node.Children.Count - 1) * SiblingVGap;
        var childY = topY + (node.SubtreeHeight - childrenHeight) / 2.0;
        var childAnchorX = dir > 0 ? placed.Right + BranchHGap : placed.Left - BranchHGap;

        foreach (var child in node.Children)
        {
            var childPlaced = PlaceHorizontalSubtree(child, childAnchorX, childY, dir, topics, connectors, byId, ct);
            var x1 = dir > 0 ? placed.Right : placed.Left;
            var x2 = dir > 0 ? childPlaced.Left : childPlaced.Right;
            var midX = (x1 + x2) / 2.0;
            connectors.Add(new PlacedConnector(
                x1, placed.CenterY,
                midX, placed.CenterY,
                midX, childPlaced.CenterY,
                x2, childPlaced.CenterY,
                child.ConnectorColor,
                StrokeWidth: 1.5));
            childY += child.SubtreeHeight + SiblingVGap;
        }

        return placed;
    }

    // ───────────────────────── Org-chart (top-down) placement ─────────────────────────

    private static void PlaceOrgChart(
        MeasuredNode root,
        List<PlacedTopic> topics,
        List<PlacedConnector> connectors,
        Dictionary<string, PlacedTopic> byId,
        CancellationToken ct)
    {
        ComputeOrgSubtreeWidth(root);
        PlaceOrgSubtree(root, leftX: 0, topY: 0, topics, connectors, byId, ct);
    }

    private static void ComputeOrgSubtreeWidth(MeasuredNode node)
    {
        if (node.Children.Count == 0)
        {
            node.SubtreeWidth = node.Width;
            return;
        }
        double sum = 0;
        foreach (var child in node.Children)
        {
            ComputeOrgSubtreeWidth(child);
            sum += child.SubtreeWidth;
        }
        sum += (node.Children.Count - 1) * OrgHGap;
        node.SubtreeWidth = Math.Max(node.Width, sum);
    }

    private static PlacedTopic PlaceOrgSubtree(
        MeasuredNode node,
        double leftX,
        double topY,
        List<PlacedTopic> topics,
        List<PlacedConnector> connectors,
        Dictionary<string, PlacedTopic> byId,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var boxX = leftX + (node.SubtreeWidth - node.Width) / 2.0;
        var placed = node.ToPlaced(boxX, topY);
        AddPlaced(placed, topics, byId);

        if (node.Children.Count == 0)
            return placed;

        var childrenWidth = node.Children.Sum(c => c.SubtreeWidth) + (node.Children.Count - 1) * OrgHGap;
        var childX = leftX + (node.SubtreeWidth - childrenWidth) / 2.0;
        var childY = placed.Bottom + OrgVGap;

        foreach (var child in node.Children)
        {
            var childPlaced = PlaceOrgSubtree(child, childX, childY, topics, connectors, byId, ct);
            var midY = (placed.Bottom + childPlaced.Top) / 2.0;
            connectors.Add(new PlacedConnector(
                placed.CenterX, placed.Bottom,
                placed.CenterX, midY,
                childPlaced.CenterX, midY,
                childPlaced.CenterX, childPlaced.Top,
                child.ConnectorColor,
                StrokeWidth: node.Depth == 0 ? 2.2 : 1.5));
            childX += child.SubtreeWidth + OrgHGap;
        }

        return placed;
    }

    // ───────────────────────── Relationships ─────────────────────────

    private static PlacedRelationship BuildRelationship(XMindRelationship rel, PlacedTopic from, PlacedTopic to)
    {
        var dx = to.CenterX - from.CenterX;
        var dy = to.CenterY - from.CenterY;

        double x1, y1, x2, y2;
        if (Math.Abs(dx) >= Math.Abs(dy))
        {
            x1 = dx >= 0 ? from.Right : from.Left;
            y1 = from.CenterY;
            x2 = dx >= 0 ? to.Left : to.Right;
            y2 = to.CenterY;
        }
        else
        {
            x1 = from.CenterX;
            y1 = dy >= 0 ? from.Bottom : from.Top;
            x2 = to.CenterX;
            y2 = dy >= 0 ? to.Top : to.Bottom;
        }

        var vx = x2 - x1;
        var vy = y2 - y1;
        var len = double.Hypot(vx, vy);
        double nx = 0, ny = -1;
        if (len > 1e-3)
        {
            nx = -vy / len;
            ny = vx / len;
            // Prefer arching upward/outward for readability when roughly horizontal.
            if (ny > 0 && Math.Abs(vx) >= Math.Abs(vy))
            {
                nx = -nx;
                ny = -ny;
            }
        }

        var curveOffset = Math.Clamp(len * 0.22, 24, 96);
        var cx = (x1 + x2) / 2.0 + nx * curveOffset;
        var cy = (y1 + y2) / 2.0 + ny * curveOffset;

        // Midpoint of quadratic Bézier at t = 0.5.
        var midX = 0.25 * x1 + 0.5 * cx + 0.25 * x2;
        var midY = 0.25 * y1 + 0.5 * cy + 0.25 * y2;

        List<MeasuredLine> labelLines = [];
        double labelW = 0, labelH = 0, labelX = midX, labelY = midY;
        if (!string.IsNullOrWhiteSpace(rel.Title))
        {
            labelLines = WrapText(rel.Title, RelFontSize, bold: false, italic: true, RelMaxTextWidth, MaxRelLines);
            var textW = labelLines.Count > 0 ? labelLines.Max(l => l.Width) : 0;
            var lineH = RelFontSize * LineHeightRatio;
            labelW = textW + 12;
            labelH = labelLines.Count * lineH + 6;
            labelX = midX - labelW / 2.0;
            labelY = midY - labelH / 2.0;
        }

        return new PlacedRelationship(
            x1, y1, cx, cy, x2, y2,
            rel.LineColor ?? DefaultRelColor,
            labelLines,
            RelFontSize,
            labelX, labelY, labelW, labelH);
    }

    // ───────────────────────── Topic measurement & styling ─────────────────────────

    private static MeasuredNode MeasureTree(
        XMindTopic topic,
        int depth,
        string? branchColor,
        bool isDetached,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        var fontSize = isDetached
            ? (depth == 0 ? DetachedRootFontSize : SubFontSize)
            : depth switch
            {
                0 => RootFontSize,
                1 => MainFontSize,
                _ => SubFontSize,
            };

        var defaultBold = isDetached ? depth == 0 : depth <= 1;
        var bold = defaultBold || (topic.Style?.Bold ?? false);
        var italic = topic.Style?.Italic ?? false;

        var padX = isDetached ? (depth == 0 ? 12.0 : 10.0) : depth switch { 0 => 20.0, 1 => 14.0, _ => 10.0 };
        var padY = isDetached ? (depth == 0 ? 8.0 : 6.0) : depth switch { 0 => 12.0, 1 => 9.0, _ => 6.0 };
        var radius = isDetached ? 7.0 : depth switch { 0 => 10.0, 1 => 8.0, _ => 6.0 };
        var maxTextWidth = depth switch { 0 => RootMaxTextWidth, 1 => MainMaxTextWidth, _ => SubMaxTextWidth };

        var (fill, stroke, strokeWidth, textColor, connectorColor) = ResolveColors(topic, depth, branchColor, isDetached);

        var titleLines = WrapText(topic.Title, fontSize, bold, italic, maxTextWidth, MaxTitleLines);
        if (titleLines.Count == 0)
            titleLines.Add(new MeasuredLine([], 0));

        var titleLineHeight = fontSize * LineHeightRatio;
        var contentWidth = titleLines.Max(l => l.Width);
        if (topic.HasNotes)
            contentWidth += NoteBadgeSpace;

        var contentHeight = titleLines.Count * titleLineHeight;

        // Image placeholder box.
        if (topic.HasImage)
        {
            contentHeight += SectionGap + ImageBoxHeight;
            contentWidth = Math.Max(contentWidth, ImageBoxWidth);
        }

        // Labels laid out as compact pill tags.
        var labelRows = LayoutLabels(topic.Labels, maxTextWidth);
        if (labelRows.Count > 0)
        {
            contentHeight += SectionGap + labelRows.Count * LabelPillHeight + (labelRows.Count - 1) * LabelGap;
            foreach (var row in labelRows)
                contentWidth = Math.Max(contentWidth, row.Width);
        }

        // Hyperlink shown as plain text only.
        MeasuredLine? hrefLine = null;
        if (!string.IsNullOrEmpty(topic.Href))
        {
            var wrappedHref = WrapText(topic.Href, MetaFontSize, bold: false, italic: false, maxTextWidth, maxLines: 1);
            if (wrappedHref.Count > 0 && wrappedHref[0].Runs.Count > 0)
            {
                hrefLine = wrappedHref[0];
                contentHeight += SectionGap + MetaFontSize * LineHeightRatio;
                contentWidth = Math.Max(contentWidth, hrefLine.Width);
            }
        }

        var boxWidth = Math.Max(MinTopicWidth, contentWidth + 2 * padX);
        var boxHeight = contentHeight + 2 * padY;

        var childNodes = new List<MeasuredNode>(topic.Children.Count);
        for (var i = 0; i < topic.Children.Count; i++)
        {
            var childBranchColor = (!isDetached && depth == 0)
                ? (topic.Children[i].Style?.LineColor ?? BranchPalette[i % BranchPalette.Length])
                : (branchColor ?? connectorColor);
            childNodes.Add(MeasureTree(topic.Children[i], depth + 1, childBranchColor, isDetached, ct));
        }

        return new MeasuredNode(
            topic,
            depth,
            isDetached,
            boxWidth,
            boxHeight,
            padX,
            padY,
            radius,
            fontSize,
            bold,
            italic,
            fill,
            stroke,
            strokeWidth,
            textColor,
            connectorColor,
            titleLines,
            labelRows,
            hrefLine,
            childNodes);
    }

    private static (string Fill, string Stroke, double StrokeWidth, string TextColor, string ConnectorColor) ResolveColors(
        XMindTopic topic,
        int depth,
        string? branchColor,
        bool isDetached)
    {
        var accent = topic.Style?.LineColor ?? branchColor ?? BranchPalette[0];

        string fill;
        string stroke;
        double strokeWidth;
        string textColor;

        if (isDetached)
        {
            fill = topic.Style?.Fill ?? DetachedFill;
            stroke = topic.Style?.LineColor ?? DetachedStroke;
            strokeWidth = depth == 0 ? 1.6 : 1.2;
            textColor = topic.Style?.TextColor ?? (topic.Style?.Fill is not null ? ContrastText(fill) : DarkText);
            return (fill, stroke, strokeWidth, textColor, stroke);
        }

        if (depth == 0)
        {
            fill = topic.Style?.Fill ?? RootDefaultFill;
            stroke = topic.Style?.LineColor ?? (topic.Style?.Fill ?? RootDefaultStroke);
            strokeWidth = 2.0;
            textColor = topic.Style?.TextColor ?? (topic.Style?.Fill is not null ? ContrastText(fill) : RootDefaultText);
            return (fill, stroke, strokeWidth, textColor, accent);
        }

        if (depth == 1)
        {
            fill = topic.Style?.Fill ?? TintHex(accent, 0.10);
            stroke = topic.Style?.LineColor ?? accent;
            strokeWidth = 1.8;
            textColor = topic.Style?.TextColor ?? (topic.Style?.Fill is not null ? ContrastText(fill) : DarkText);
            return (fill, stroke, strokeWidth, textColor, stroke);
        }

        fill = topic.Style?.Fill ?? "#FFFFFF";
        stroke = topic.Style?.LineColor ?? (branchColor is not null ? TintHex(branchColor, 0.55) : SubBorder);
        strokeWidth = 1.2;
        textColor = topic.Style?.TextColor ?? (topic.Style?.Fill is not null ? ContrastText(fill) : BodyText);
        return (fill, stroke, strokeWidth, textColor, topic.Style?.LineColor ?? branchColor ?? SubBorder);
    }

    private static List<LabelRow> LayoutLabels(IReadOnlyList<string> labels, double maxWidth)
    {
        var rows = new List<LabelRow>();
        if (labels.Count == 0)
            return rows;

        var face = CadFonts.Resolve(null, bold: false, italic: false);
        var current = new List<MeasuredLabel>();
        double rowWidth = 0;

        foreach (var label in labels)
        {
            var runs = CanvasFonts.Layout(label, face);
            var textW = runs.Sum(r => r.Advance) * MetaFontSize;
            var pillW = Math.Min(maxWidth, textW + 2 * LabelPillPadX);
            if (textW + 2 * LabelPillPadX > maxWidth)
            {
                var truncated = WrapText(label, MetaFontSize, bold: false, italic: false, maxWidth - 2 * LabelPillPadX, maxLines: 1);
                if (truncated.Count > 0)
                {
                    runs = [.. truncated[0].Runs];
                    textW = truncated[0].Width;
                    pillW = textW + 2 * LabelPillPadX;
                }
            }

            var added = current.Count == 0 ? pillW : LabelGap + pillW;
            if (current.Count > 0 && rowWidth + added > maxWidth)
            {
                rows.Add(new LabelRow(current, rowWidth));
                if (rows.Count >= MaxLabelRows)
                    return rows;
                current = [];
                rowWidth = 0;
                added = pillW;
            }

            current.Add(new MeasuredLabel(runs, textW, pillW));
            rowWidth += added;
        }

        if (current.Count > 0 && rows.Count < MaxLabelRows)
            rows.Add(new LabelRow(current, rowWidth));

        return rows;
    }

    // ───────────────────────── Text wrapping & measurement ─────────────────────────

    internal static List<MeasuredLine> WrapText(
        string text,
        double fontSize,
        bool bold,
        bool italic,
        double maxWidth,
        int maxLines)
    {
        var result = new List<MeasuredLine>();
        if (string.IsNullOrEmpty(text))
            return result;

        var face = CadFonts.Resolve(null, bold, italic);
        var paragraphs = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');
        var truncated = false;

        foreach (var para in paragraphs)
        {
            if (result.Count >= maxLines)
            {
                truncated = true;
                break;
            }

            if (para.Length == 0)
            {
                result.Add(new MeasuredLine([], 0));
                continue;
            }

            var line = new StringBuilder();
            double lineWidth = 0;

            foreach (var token in Tokenize(para))
            {
                if (result.Count >= maxLines)
                {
                    truncated = true;
                    break;
                }

                var isSpace = char.IsWhiteSpace(token[0]);
                if (isSpace && line.Length == 0)
                    continue;

                var tokenRuns = CanvasFonts.Layout(token, face);
                var tokenWidth = tokenRuns.Sum(r => r.Advance) * fontSize;

                if (line.Length > 0 && lineWidth + tokenWidth > maxWidth)
                {
                    CommitLine(result, line, face, fontSize);
                    line.Clear();
                    lineWidth = 0;

                    if (result.Count >= maxLines)
                    {
                        truncated = true;
                        break;
                    }

                    if (isSpace)
                        continue;
                }

                if (!isSpace && tokenWidth > maxWidth && token.Length > 1)
                {
                    // Break an extra-long word (e.g. URL) grapheme-by-grapheme.
                    for (var i = 0; i < token.Length;)
                    {
                        var charLen = char.IsSurrogatePair(token, i) ? 2 : 1;
                        var piece = token.Substring(i, charLen);
                        var pieceWidth = CanvasFonts.Layout(piece, face).Sum(r => r.Advance) * fontSize;
                        if (line.Length > 0 && lineWidth + pieceWidth > maxWidth)
                        {
                            CommitLine(result, line, face, fontSize);
                            line.Clear();
                            lineWidth = 0;
                            if (result.Count >= maxLines)
                            {
                                truncated = true;
                                break;
                            }
                        }
                        line.Append(piece);
                        lineWidth += pieceWidth;
                        i += charLen;
                    }
                    continue;
                }

                line.Append(token);
                lineWidth += tokenWidth;
            }

            if (line.Length > 0 && result.Count < maxLines)
                CommitLine(result, line, face, fontSize);
        }

        if (truncated && result.Count > 0)
        {
            var last = result[^1];
            var lastText = string.Concat(last.Runs.Select(r => r.Text)).TrimEnd();
            if (!lastText.EndsWith('\u2026'))
            {
                var withEllipsis = lastText + "\u2026";
                var runs = CanvasFonts.Layout(withEllipsis, face);
                result[^1] = new MeasuredLine(runs, runs.Sum(r => r.Advance) * fontSize);
            }
        }

        return result;
    }

    private static void CommitLine(List<MeasuredLine> result, StringBuilder line, SKTypeface face, double fontSize)
    {
        var text = line.ToString().TrimEnd();
        if (text.Length == 0)
        {
            result.Add(new MeasuredLine([], 0));
            return;
        }
        var runs = CanvasFonts.Layout(text, face);
        result.Add(new MeasuredLine(runs, runs.Sum(r => r.Advance) * fontSize));
    }

    /// <summary>Splits into whitespace runs, individual CJK characters, and non-CJK words.</summary>
    private static IEnumerable<string> Tokenize(string text)
    {
        var start = 0;
        var i = 0;
        while (i < text.Length)
        {
            var width = char.IsSurrogatePair(text, i) ? 2 : 1;
            var cp = width == 2 ? char.ConvertToUtf32(text[i], text[i + 1]) : text[i];
            if (char.IsWhiteSpace(text[i]))
            {
                if (i > start)
                    yield return text[start..i];
                var end = i;
                while (end < text.Length && char.IsWhiteSpace(text[end]))
                    end++;
                yield return " ";
                start = i = end;
                continue;
            }
            if (IsCjkBreakable(cp))
            {
                if (i > start)
                    yield return text[start..i];
                yield return text.Substring(i, width);
                start = i + width;
            }
            i += width;
        }
        if (start < text.Length)
            yield return text[start..];
    }

    private static bool IsCjkBreakable(int cp) =>
        cp is >= 0x2E80 and <= 0x9FFF
            or >= 0xAC00 and <= 0xD7AF
            or >= 0xF900 and <= 0xFAFF
            or >= 0xFF00 and <= 0xFFEF
            or >= 0x20000 and <= 0x3FFFF;

    // ───────────────────────── Colour helpers ─────────────────────────

    private static string TintHex(string hex, double amount)
    {
        if (!TryParseRgb(hex, out var r, out var g, out var b))
            return "#F1F5F9";
        static byte Mix(byte c, double a) => (byte)Math.Round(255 + (c - 255) * a);
        return $"#{Mix(r, amount):X2}{Mix(g, amount):X2}{Mix(b, amount):X2}";
    }

    private static string ContrastText(string hex)
    {
        if (!TryParseRgb(hex, out var r, out var g, out var b))
            return DarkText;
        var luminance = (0.299 * r + 0.587 * g + 0.114 * b) / 255.0;
        return luminance < 0.52 ? "#FFFFFF" : DarkText;
    }

    private static bool TryParseRgb(string hex, out byte r, out byte g, out byte b)
    {
        r = g = b = 0;
        if (hex.Length != 7 || hex[0] != '#')
            return false;
        if (!uint.TryParse(hex.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var rgb))
            return false;
        r = (byte)((rgb >> 16) & 0xFF);
        g = (byte)((rgb >> 8) & 0xFF);
        b = (byte)(rgb & 0xFF);
        return true;
    }

    private static void AddPlaced(PlacedTopic placed, List<PlacedTopic> list, Dictionary<string, PlacedTopic> byId)
    {
        list.Add(placed);
        if (!string.IsNullOrEmpty(placed.Id))
            byId.TryAdd(placed.Id, placed);
    }

    // ───────────────────────── Layout records ─────────────────────────

    internal sealed record MeasuredLine(IReadOnlyList<GlyphRun> Runs, double Width);

    internal sealed record MeasuredLabel(IReadOnlyList<GlyphRun> Runs, double TextWidth, double PillWidth);

    internal sealed record LabelRow(IReadOnlyList<MeasuredLabel> Labels, double Width);

    private sealed class MeasuredNode(
        XMindTopic topic,
        int depth,
        bool isDetached,
        double width,
        double height,
        double padX,
        double padY,
        double radius,
        double fontSize,
        bool bold,
        bool italic,
        string fill,
        string stroke,
        double strokeWidth,
        string textColor,
        string connectorColor,
        List<MeasuredLine> titleLines,
        List<LabelRow> labelRows,
        MeasuredLine? hrefLine,
        List<MeasuredNode> children)
    {
        public XMindTopic Topic { get; } = topic;
        public int Depth { get; } = depth;
        public bool IsDetached { get; } = isDetached;
        public double Width { get; } = width;
        public double Height { get; } = height;
        public double PadX { get; } = padX;
        public double PadY { get; } = padY;
        public double Radius { get; } = radius;
        public double FontSize { get; } = fontSize;
        public bool Bold { get; } = bold;
        public bool Italic { get; } = italic;
        public string Fill { get; } = fill;
        public string Stroke { get; } = stroke;
        public double StrokeWidth { get; } = strokeWidth;
        public string TextColor { get; } = textColor;
        public string ConnectorColor { get; } = connectorColor;
        public List<MeasuredLine> TitleLines { get; } = titleLines;
        public List<LabelRow> LabelRows { get; } = labelRows;
        public MeasuredLine? HrefLine { get; } = hrefLine;
        public List<MeasuredNode> Children { get; } = children;
        public double SubtreeHeight { get; set; }
        public double SubtreeWidth { get; set; }

        public PlacedTopic ToPlaced(double x, double y) => new(
            Topic.Id,
            x, y,
            Width, Height,
            PadX, PadY,
            Radius,
            FontSize,
            Bold, Italic,
            Fill, Stroke, StrokeWidth, TextColor,
            IsDetached && Depth == 0,
            Topic.HasNotes,
            Topic.HasImage,
            TitleLines,
            LabelRows,
            HrefLine);
    }

    internal sealed record PlacedTopic(
        string Id,
        double X,
        double Y,
        double Width,
        double Height,
        double PadX,
        double PadY,
        double Radius,
        double FontSize,
        bool Bold,
        bool Italic,
        string Fill,
        string Stroke,
        double StrokeWidth,
        string TextColor,
        bool DashedBorder,
        bool HasNotes,
        bool HasImage,
        IReadOnlyList<MeasuredLine> TitleLines,
        IReadOnlyList<LabelRow> LabelRows,
        MeasuredLine? HrefLine)
    {
        public double Left => X;
        public double Top => Y;
        public double Right => X + Width;
        public double Bottom => Y + Height;
        public double CenterX => X + Width / 2.0;
        public double CenterY => Y + Height / 2.0;
    }

    internal sealed record PlacedConnector(
        double X1,
        double Y1,
        double Cx1,
        double Cy1,
        double Cx2,
        double Cy2,
        double X2,
        double Y2,
        string Color,
        double StrokeWidth);

    internal sealed record PlacedRelationship(
        double X1,
        double Y1,
        double ControlX,
        double ControlY,
        double X2,
        double Y2,
        string Color,
        IReadOnlyList<MeasuredLine> LabelLines,
        double LabelFontSize,
        double LabelX,
        double LabelY,
        double LabelWidth,
        double LabelHeight);

    internal sealed record LaidSheet(
        string Title,
        string? Background,
        double Width,
        double Height,
        MeasuredLine? HeaderLine,
        IReadOnlyList<PlacedTopic> Topics,
        IReadOnlyList<PlacedConnector> Connectors,
        IReadOnlyList<PlacedRelationship> Relationships);

    internal sealed record PlacedSheet(
        LaidSheet Sheet,
        double OffsetX,
        double OffsetY,
        double HeaderX,
        double? HeaderY,
        double? DividerY);

    internal sealed record DocumentLayout(
        double Width,
        double Height,
        string Background,
        IReadOnlyList<PlacedSheet> Sheets);
}
