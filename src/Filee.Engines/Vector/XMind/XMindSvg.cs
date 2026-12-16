// Writes a laid-out XMindWorkbook as standalone SVG (UTF-8 without BOM), with strict XML escaping, bounded SVG size,
// and atomic temp-then-move file writing so a failure never leaves a partial file or overwrites an existing output.

using System.Globalization;
using System.Text;
using Filee.Core.Conversion;
using Filee.Engines.Cad;
using SkiaSharp;

namespace Filee.Engines.Vector.XMind;

/// <summary>Renders an <see cref="XMindWorkbook"/> to SVG.</summary>
internal static class XMindSvg
{
    /// <summary>Maximum emitted SVG length in characters (64 MB).</summary>
    public const int MaxSvgLength = 64 * 1024 * 1024;

    private const double LineHeightRatio = 1.35;
    private const double MetaFontSize = 10.5;
    private const double SheetHeaderFontSize = 18;
    private const double ImageBoxWidth = 54;
    private const double ImageBoxHeight = 26;
    private const double LabelPillHeight = 18;
    private const double LabelPillPadX = 6;
    private const double LabelGap = 4;
    private const double SectionGap = 6;

    /// <summary>Reads <paramref name="inputPath"/> and returns the rendered SVG text (for tests and inspection).</summary>
    internal static string RenderFile(string inputPath, CancellationToken ct = default) =>
        Render(XMindFile.Read(inputPath, ct), ct);

    /// <summary>Renders <paramref name="workbook"/> to SVG text.</summary>
    public static string Render(XMindWorkbook workbook, CancellationToken ct = default)
    {
        var layout = XMindLayout.Build(workbook, ct);
        return Render(layout, ct);
    }

    /// <summary>Renders a single <paramref name="sheet"/> to standalone SVG text (one page per sheet for PDF output).</summary>
    public static string Render(XMindSheet sheet, CancellationToken ct = default) =>
        Render(new XMindWorkbook([sheet]), ct);

    /// <summary>Renders <paramref name="workbook"/> and writes it atomically to <paramref name="outputPath"/>.</summary>
    public static void WriteSvg(XMindWorkbook workbook, string outputPath, CancellationToken ct = default)
    {
        var svg = Render(workbook, ct);
        WriteTextAtomically(outputPath, svg, ct);
    }

    /// <summary>Writes UTF-8 (no BOM) text via a sibling temp file so a failure never leaves a half file or touches an existing one.</summary>
    internal static void WriteTextAtomically(string outputPath, string content, CancellationToken ct) =>
        WriteAtomically(outputPath, stream =>
        {
            using var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), bufferSize: 65536, leaveOpen: true);
            writer.Write(content);
            writer.Flush();
        }, ct);

    /// <summary>Writes to a sibling temp file and moves into place on success.</summary>
    internal static void WriteAtomically(string outputPath, Action<Stream> write, CancellationToken ct)
    {
        var full = Path.GetFullPath(outputPath);
        var directory = Path.GetDirectoryName(full)!;
        var temp = Path.Combine(directory, $".{Path.GetFileName(full)}.{Guid.NewGuid():N}.tmp");
        try
        {
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                write(file);
            ct.ThrowIfCancellationRequested();
            File.Move(temp, full, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp))
            {
                try { File.Delete(temp); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    private static string Render(XMindLayout.DocumentLayout doc, CancellationToken ct)
    {
        var sb = new StringBuilder(16_384);
        sb.Append($"""<svg xmlns="http://www.w3.org/2000/svg" width="{N(doc.Width)}" height="{N(doc.Height)}" viewBox="0 0 {N(doc.Width)} {N(doc.Height)}">""");
        sb.Append($"""<rect x="0" y="0" width="{N(doc.Width)}" height="{N(doc.Height)}" fill="{doc.Background}"/>""");

        foreach (var placed in doc.Sheets)
        {
            ct.ThrowIfCancellationRequested();
            var sheet = placed.Sheet;

            if (placed.DividerY is { } divY)
            {
                sb.Append($"""<line x1="{N(placed.HeaderX)}" y1="{N(divY)}" x2="{N(doc.Width - placed.HeaderX)}" y2="{N(divY)}" stroke="#E2E8F0" stroke-width="1.5"/>""");
            }

            if (placed.HeaderY is { } headerY && sheet.HeaderLine is { } headerLine)
            {
                var baseline = headerY + SheetHeaderFontSize * 0.95;
                AppendRuns(sb, placed.HeaderX, baseline, headerLine.Runs, SheetHeaderFontSize, bold: true, italic: false, "#0F172A");
            }

            if (doc.Sheets.Count > 1 && sheet.Background is { } sheetBg && !sheetBg.Equals(doc.Background, StringComparison.OrdinalIgnoreCase))
            {
                sb.Append($"""<rect x="{N(placed.OffsetX - 12)}" y="{N(placed.OffsetY - 12)}" width="{N(sheet.Width + 24)}" height="{N(sheet.Height + 24)}" rx="10" ry="10" fill="{sheetBg}"/>""");
            }

            // 1. Branch connectors underneath topics.
            foreach (var c in sheet.Connectors)
            {
                ct.ThrowIfCancellationRequested();
                var x1 = c.X1 + placed.OffsetX;
                var y1 = c.Y1 + placed.OffsetY;
                var cx1 = c.Cx1 + placed.OffsetX;
                var cy1 = c.Cy1 + placed.OffsetY;
                var cx2 = c.Cx2 + placed.OffsetX;
                var cy2 = c.Cy2 + placed.OffsetY;
                var x2 = c.X2 + placed.OffsetX;
                var y2 = c.Y2 + placed.OffsetY;
                sb.Append($"""<path d="M{N(x1)} {N(y1)} C{N(cx1)} {N(cy1)}, {N(cx2)} {N(cy2)}, {N(x2)} {N(y2)}" fill="none" stroke="{c.Color}" stroke-width="{N(c.StrokeWidth)}" stroke-linecap="round"/>""");
                CheckLength(sb);
            }

            // 2. Topics.
            foreach (var topic in sheet.Topics)
            {
                ct.ThrowIfCancellationRequested();
                AppendTopic(sb, topic, placed.OffsetX, placed.OffsetY);
                CheckLength(sb);
            }

            // 3. Relationships on top (dashed curve + arrowhead + optional midpoint label).
            foreach (var rel in sheet.Relationships)
            {
                ct.ThrowIfCancellationRequested();
                AppendRelationship(sb, rel, placed.OffsetX, placed.OffsetY);
                CheckLength(sb);
            }
        }

        sb.Append("</svg>");
        CheckLength(sb);
        return sb.ToString();
    }

    private static void AppendTopic(StringBuilder sb, XMindLayout.PlacedTopic t, double ox, double oy)
    {
        var x = t.X + ox;
        var y = t.Y + oy;

        sb.Append($"""<rect x="{N(x)}" y="{N(y)}" width="{N(t.Width)}" height="{N(t.Height)}" rx="{N(t.Radius)}" ry="{N(t.Radius)}" fill="{t.Fill}" stroke="{t.Stroke}" stroke-width="{N(t.StrokeWidth)}" """);
        if (t.DashedBorder)
            sb.Append("""stroke-dasharray="5 3" """);
        sb.Append("/>");

        var cursorY = y + t.PadY;
        var lineH = t.FontSize * LineHeightRatio;
        var textX = x + t.PadX;

        // Title lines.
        foreach (var line in t.TitleLines)
        {
            if (line.Runs.Count > 0)
            {
                var baseline = cursorY + (lineH - t.FontSize) / 2.0 + t.FontSize * 0.82;
                AppendRuns(sb, textX, baseline, line.Runs, t.FontSize, t.Bold, t.Italic, t.TextColor);
            }
            cursorY += lineH;
        }

        // Small note indicator icon in the top-right corner.
        if (t.HasNotes)
            AppendNoteBadge(sb, x + t.Width - t.PadX - 13, y + t.PadY + 1, t.TextColor);

        // Placeholder box when the topic carries an image.
        if (t.HasImage)
        {
            cursorY += SectionGap;
            AppendImagePlaceholder(sb, textX, cursorY);
            cursorY += ImageBoxHeight;
        }

        // Labels as small rounded pills.
        if (t.LabelRows.Count > 0)
        {
            cursorY += SectionGap;
            for (var r = 0; r < t.LabelRows.Count; r++)
            {
                var row = t.LabelRows[r];
                var px = textX;
                foreach (var pill in row.Labels)
                {
                    sb.Append($"""<rect x="{N(px)}" y="{N(cursorY)}" width="{N(pill.PillWidth)}" height="{N(LabelPillHeight)}" rx="4" ry="4" fill="#EEF2FF" stroke="#C7D2FE" stroke-width="0.8"/>""");
                    var baseline = cursorY + (LabelPillHeight - MetaFontSize) / 2.0 + MetaFontSize * 0.80;
                    AppendRuns(sb, px + LabelPillPadX, baseline, pill.Runs, MetaFontSize, bold: false, italic: false, "#3730A3");
                    px += pill.PillWidth + LabelGap;
                }
                cursorY += LabelPillHeight + (r + 1 < t.LabelRows.Count ? LabelGap : 0);
            }
        }

        // Hyperlink as text only.
        if (t.HrefLine is { } hrefLine)
        {
            cursorY += SectionGap;
            var hrefH = MetaFontSize * LineHeightRatio;
            var baseline = cursorY + (hrefH - MetaFontSize) / 2.0 + MetaFontSize * 0.82;
            var linkColor = t.TextColor.Equals("#FFFFFF", StringComparison.OrdinalIgnoreCase) ? "#BFDBFE" : "#2563EB";
            AppendRuns(sb, textX, baseline, hrefLine.Runs, MetaFontSize, bold: false, italic: false, linkColor);
        }
    }

    private static void AppendNoteBadge(StringBuilder sb, double x, double y, string color)
    {
        sb.Append($"""<rect x="{N(x)}" y="{N(y)}" width="12" height="14" rx="2" ry="2" fill="none" stroke="{color}" stroke-width="1.1" opacity="0.75"/>""");
        sb.Append($"""<line x1="{N(x + 2.5)}" y1="{N(y + 4.5)}" x2="{N(x + 9.5)}" y2="{N(y + 4.5)}" stroke="{color}" stroke-width="1" opacity="0.75"/>""");
        sb.Append($"""<line x1="{N(x + 2.5)}" y1="{N(y + 7.5)}" x2="{N(x + 9.5)}" y2="{N(y + 7.5)}" stroke="{color}" stroke-width="1" opacity="0.75"/>""");
        sb.Append($"""<line x1="{N(x + 2.5)}" y1="{N(y + 10.5)}" x2="{N(x + 7.5)}" y2="{N(y + 10.5)}" stroke="{color}" stroke-width="1" opacity="0.75"/>""");
    }

    private static void AppendImagePlaceholder(StringBuilder sb, double x, double y)
    {
        sb.Append($"""<rect x="{N(x)}" y="{N(y)}" width="{N(ImageBoxWidth)}" height="{N(ImageBoxHeight)}" rx="4" ry="4" fill="#F1F5F9" stroke="#94A3B8" stroke-width="1" stroke-dasharray="3 2"/>""");
        // Simple mountain + sun glyph inside the placeholder box.
        sb.Append($"""<circle cx="{N(x + 14)}" cy="{N(y + 9)}" r="2.8" fill="#94A3B8"/>""");
        sb.Append($"""<path d="M{N(x + 8)} {N(y + 21)} L{N(x + 21)} {N(y + 12)} L{N(x + 31)} {N(y + 18)} L{N(x + 38)} {N(y + 14)} L{N(x + 46)} {N(y + 21)} Z" fill="#94A3B8" opacity="0.65"/>""");
    }

    private static void AppendRelationship(StringBuilder sb, XMindLayout.PlacedRelationship rel, double ox, double oy)
    {
        var x1 = rel.X1 + ox;
        var y1 = rel.Y1 + oy;
        var cx = rel.ControlX + ox;
        var cy = rel.ControlY + oy;
        var x2 = rel.X2 + ox;
        var y2 = rel.Y2 + oy;

        sb.Append($"""<path d="M{N(x1)} {N(y1)} Q{N(cx)} {N(cy)}, {N(x2)} {N(y2)}" fill="none" stroke="{rel.Color}" stroke-width="1.5" stroke-dasharray="6 4" stroke-linecap="round"/>""");

        // Arrowhead at (x2, y2) oriented along tangent from control point (cx, cy) -> (x2, y2).
        var tx = x2 - cx;
        var ty = y2 - cy;
        var tLen = double.Hypot(tx, ty);
        if (tLen > 1e-3)
        {
            var ux = tx / tLen;
            var uy = ty / tLen;
            const double arrowLen = 8.5;
            const double arrowHalf = 4.2;
            var ax1 = x2 - ux * arrowLen - uy * arrowHalf;
            var ay1 = y2 - uy * arrowLen + ux * arrowHalf;
            var ax2 = x2 - ux * arrowLen + uy * arrowHalf;
            var ay2 = y2 - uy * arrowLen - ux * arrowHalf;
            sb.Append($"""<polygon points="{N(x2)},{N(y2)} {N(ax1)},{N(ay1)} {N(ax2)},{N(ay2)}" fill="{rel.Color}"/>""");
        }

        if (rel.LabelLines.Count > 0)
        {
            var lx = rel.LabelX + ox;
            var ly = rel.LabelY + oy;
            sb.Append($"""<rect x="{N(lx)}" y="{N(ly)}" width="{N(rel.LabelWidth)}" height="{N(rel.LabelHeight)}" rx="4" ry="4" fill="#FFFFFF" stroke="{rel.Color}" stroke-width="0.9"/>""");
            var lineH = rel.LabelFontSize * LineHeightRatio;
            var textY = ly + 3;
            foreach (var line in rel.LabelLines)
            {
                if (line.Runs.Count > 0)
                {
                    var textX = lx + (rel.LabelWidth - line.Width) / 2.0;
                    var baseline = textY + (lineH - rel.LabelFontSize) / 2.0 + rel.LabelFontSize * 0.82;
                    AppendRuns(sb, textX, baseline, line.Runs, rel.LabelFontSize, bold: false, italic: true, rel.Color);
                }
                textY += lineH;
            }
        }
    }

    private static void AppendRuns(
        StringBuilder sb,
        double startX,
        double baselineY,
        IReadOnlyList<GlyphRun> runs,
        double fontSize,
        bool bold,
        bool italic,
        string fill)
    {
        var x = startX;
        foreach (var run in runs)
        {
            var clean = CleanXml(run.Text);
            if (clean.Length > 0)
            {
                sb.Append($"""<text x="{N(x)}" y="{N(baselineY)}" font-family="{EscapeAttribute(FamilyList(run.Typeface))}" font-size="{N(fontSize)}" """);
                if (bold)
                    sb.Append("""font-weight="bold" """);
                if (italic)
                    sb.Append("""font-style="italic" """);
                sb.Append($"""fill="{fill}" xml:space="preserve">""");
                AppendEscaped(sb, clean);
                sb.Append("</text>");
            }
            x += run.Advance * fontSize;
        }
    }

    private static string FamilyList(SKTypeface face)
    {
        var family = face.FamilyName;
        var generic = face.IsFixedPitch ? "monospace" : "sans-serif";
        return string.IsNullOrEmpty(family) ? generic : $"'{family.Replace("'", "", StringComparison.Ordinal)}', {generic}";
    }

    /// <summary>Drops characters that XML 1.0 forbids (control characters, lone surrogates).</summary>
    private static string CleanXml(string text)
    {
        StringBuilder? clean = null;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            var keep = c is '\t' or '\n' or '\r' || (c >= 0x20 && c < 0xD800) || (c >= 0xE000 && c <= 0xFFFD);
            var step = 1;
            if (!keep && char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                keep = true;
                step = 2;
            }
            if (!keep)
            {
                clean ??= new StringBuilder(text, 0, i, text.Length);
                i += step - 1;
                continue;
            }
            clean?.Append(text, i, step);
            i += step - 1;
        }
        return clean?.ToString() ?? text;
    }

    private static void AppendEscaped(StringBuilder sb, string text)
    {
        foreach (var c in text)
        {
            _ = c switch
            {
                '<' => sb.Append("&lt;"),
                '>' => sb.Append("&gt;"),
                '&' => sb.Append("&amp;"),
                '\t' or '\n' or '\r' => sb.Append(' '),
                _ => sb.Append(c),
            };
        }
    }

    private static string EscapeAttribute(string text) =>
        CleanXml(text)
            .Replace("&", "&amp;", StringComparison.Ordinal)
            .Replace("\"", "&quot;", StringComparison.Ordinal)
            .Replace("<", "&lt;", StringComparison.Ordinal);

    private static string N(double value) => Math.Round(value, 2).ToString("0.##", CultureInfo.InvariantCulture);

    private static void CheckLength(StringBuilder sb)
    {
        if (sb.Length > MaxSvgLength)
            throw new ConversionRefusedException("error.document_too_large", "SVG drawing exceeds size limit");
    }
}
