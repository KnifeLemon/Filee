// Draws Mermaid diagram primitives into standalone SVG with invariant numbers, XML escaping, and CJK-capable font
// families, using the same CanvasSvg writer as Obsidian boards.

using System.Text;
using Filee.Engines.Vector.Canvas;
using SkiaSharp;

namespace Filee.Engines.Vector.Mermaid;

/// <summary>Collects the SVG of one Mermaid diagram.</summary>
internal sealed class MermaidCanvas
{
    public const double Margin = 24;
    private readonly CanvasSvg _svg = new("error.mermaid_too_large");

    public MermaidCanvas(double width, double height, string? title = null)
    {
        Width = width;
        Height = height;
        _svg.Raw($"""<svg xmlns="http://www.w3.org/2000/svg" xmlns:xlink="http://www.w3.org/1999/xlink" width="{N(width)}" height="{N(height)}" viewBox="0 0 {N(width)} {N(height)}">""");
        _svg.Raw($"""<rect x="0" y="0" width="{N(width)}" height="{N(height)}" fill="#ffffff"/>""");
        if (title is { Length: > 0 })
            Text(width / 2, Margin + 12, title, MermaidText.TitleSize, bold: true, color: MermaidPalette.Text, align: "middle");
    }

    public double Width { get; }
    public double Height { get; }

    public static string N(double value) => CanvasSvg.N(value);

    public void Rect(double x, double y, double w, double h, string fill, string? stroke = null,
        double radius = 0, double strokeWidth = 1, bool dashed = false)
    {
        var extra = dashed ? """stroke-dasharray="6 4" """ : null;
        _svg.Rect(x, y, w, h, radius, fill, stroke, strokeWidth, extra);
    }

    public void Ellipse(double cx, double cy, double rx, double ry, string fill, string? stroke = null,
        double strokeWidth = 1, bool dashed = false)
    {
        var extra = dashed ? " stroke-dasharray=\"6 4\"" : "";
        _svg.Raw($"""<ellipse cx="{N(cx)}" cy="{N(cy)}" rx="{N(Math.Max(0, rx))}" ry="{N(Math.Max(0, ry))}" fill="{fill}" """);
        if (stroke is not null)
            _svg.Raw($"""stroke="{stroke}" stroke-width="{N(strokeWidth)}"{extra} """);
        _svg.Raw("/>");
    }

    public void Polygon(IReadOnlyList<(double X, double Y)> points, string fill, string? stroke = null,
        double strokeWidth = 1)
    {
        if (points.Count == 0)
            return;
        var sb = new StringBuilder();
        foreach (var (x, y) in points)
            sb.Append(CanvasSvg.N(x)).Append(',').Append(CanvasSvg.N(y)).Append(' ');
        _svg.Raw($"""<polygon points="{sb.ToString().TrimEnd()}" fill="{fill}" """);
        if (stroke is not null)
            _svg.Raw($"""stroke="{stroke}" stroke-width="{N(strokeWidth)}" """);
        _svg.Raw("/>");
    }

    public void Path(string d, string? stroke, double width = 1.5, bool dashed = false, string fill = "none")
    {
        var extra = dashed ? """stroke-dasharray="6 4" """ : null;
        _svg.Path(d, fill, stroke, width, extra);
    }

    public void Line(double x1, double y1, double x2, double y2, string color, double width = 1.5, bool dashed = false)
    {
        var extra = dashed ? """stroke-dasharray="6 4" """ : null;
        _svg.Raw($"""<line x1="{N(x1)}" y1="{N(y1)}" x2="{N(x2)}" y2="{N(y2)}" stroke="{color}" stroke-width="{N(width)}" stroke-linecap="round" {extra}/>""");
    }

    /// <summary>Draws a polyline with an optional arrow head at the end (and/or start) computed geometrically.</summary>
    public void Arrow(IReadOnlyList<(double X, double Y)> points, string color, double width = 1.6,
        bool dashed = false, bool endArrow = true, bool startArrow = false, double head = 9)
    {
        if (points.Count < 2)
            return;
        Path(PathData(points), color, width, dashed);
        if (endArrow)
        {
            var a = points[^2];
            var b = points[^1];
            Head(b.X, b.Y, a.X, a.Y, color, head);
        }
        if (startArrow)
        {
            var a = points[1];
            var b = points[0];
            Head(b.X, b.Y, a.X, a.Y, color, head);
        }
    }

    private void Head(double x, double y, double fromX, double fromY, string color, double size)
    {
        var dx = x - fromX;
        var dy = y - fromY;
        var length = Math.Sqrt(dx * dx + dy * dy);
        if (length < 0.01)
            return;
        dx /= length;
        dy /= length;
        var px = -dy;
        var py = dx;
        Polygon(
        [
            (x, y),
            (x - dx * size + px * size * 0.45, y - dy * size + py * size * 0.45),
            (x - dx * size - px * size * 0.45, y - dy * size - py * size * 0.45),
        ], color);
    }

    private static string PathData(IReadOnlyList<(double X, double Y)> points)
    {
        var sb = new StringBuilder();
        for (var i = 0; i < points.Count; i++)
        {
            sb.Append(i == 0 ? 'M' : 'L').Append(' ').Append(N(points[i].X)).Append(' ').Append(N(points[i].Y)).Append(' ');
        }
        return sb.ToString().TrimEnd();
    }

    public void Text(double x, double y, string text, double size = MermaidText.FontSize, bool bold = false,
        bool italic = false, string color = MermaidPalette.Text, string align = "middle", bool mono = false)
    {
        if (string.IsNullOrEmpty(text))
            return;
        var face = MermaidText.Face(bold, italic, mono);
        var lines = text.Replace("\r\n", "\n").Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var dx = align switch
            {
                "middle" => -MermaidText.Width(lines[i], size, bold, italic, mono) / 2,
                "end" => -MermaidText.Width(lines[i], size, bold, italic, mono),
                _ => 0,
            };
            _svg.Text(x + dx, y + i * size * 1.35 + size * 0.85, lines[i], face, size, bold, italic, color);
        }
    }

    /// <summary>Draws centred wrapped lines starting at <paramref name="y"/> (the top of the first line).</summary>
    public void CenteredLines(double cx, double y, IReadOnlyList<string> lines, double size = MermaidText.FontSize,
        bool bold = false, string color = MermaidPalette.Text)
    {
        for (var i = 0; i < lines.Count; i++)
            Text(cx, y + i * size * 1.35, lines[i], size, bold, color: color, align: "middle");
    }

    /// <summary>Draws a label with a white backing so edges don't run through it.</summary>
    public void LabelBox(double cx, double cy, string text, double size = MermaidText.SmallSize)
    {
        if (string.IsNullOrEmpty(text))
            return;
        var w = MermaidText.Width(text, size) + 10;
        var h = size + 8;
        Rect(cx - w / 2, cy - h / 2, w, h, "#ffffff");
        Text(cx, cy - h / 2, text, size, color: MermaidPalette.LabelText, align: "middle");
    }

    /// <summary>A cluster or frame: light tinted background, dashed or solid border and a title tab.</summary>
    public void Frame(double x, double y, double w, double h, string? title, string fill, string stroke)
    {
        Rect(x, y, w, h, fill, stroke, radius: 4, strokeWidth: 1.2, dashed: true);
        if (title is { Length: > 0 })
        {
            var tw = MermaidText.Width(title, MermaidText.SmallSize, bold: true) + 16;
            Rect(x + 8, y + 4, tw, MermaidText.SmallSize + 10, stroke, radius: 3);
            Text(x + 8 + tw / 2, y + 4, title, MermaidText.SmallSize, bold: true, color: "#ffffff", align: "middle");
        }
    }

    public string Finish()
    {
        _svg.Raw("</svg>");
        return _svg.ToString();
    }
}
